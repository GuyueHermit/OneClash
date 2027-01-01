// SPDX-License-Identifier: GPL-3.0-only
// VpnService adapter. There is no outbound dialer or policy engine here.
// Only connect to authenticated loopback inbounds in the official process.
package main

import (
	"context"
	"encoding/json"
	"fmt"
	"net"
	"net/netip"
	"os"
	"sync"
	"time"

	tun "github.com/metacubex/sing-tun"
	vmess "github.com/metacubex/sing-vmess"
	"github.com/metacubex/sing/common/buf"
	"github.com/metacubex/sing/common/bufio"
	"github.com/metacubex/sing/common/logger"
	M "github.com/metacubex/sing/common/metadata"
	N "github.com/metacubex/sing/common/network"
)

type config struct {
	Port, DNS     int
	Key, Resolver string
}

type endpoint struct {
	addr   string
	client *vmess.Client
}

type pair struct {
	src, dst netip.AddrPort
}

type handler struct {
	data, resolver endpoint
	sync.Mutex
	sessions map[pair]chan *buf.Buffer
	tcp      chan struct{}
}

func local(port int, key string) (endpoint, error) {
	if port < 1024 || port > 65535 || len(key) != 36 {
		return endpoint{}, os.ErrInvalid
	}
	peer, err := vmess.NewClient(key, "auto", 0)
	if err != nil {
		return endpoint{}, err
	}
	addr := fmt.Sprintf("127.0.0.1:%d", port)
	c, err := net.DialTimeout("tcp4", addr, 2*time.Second)
	if err != nil {
		return endpoint{}, err
	}
	c.Close()
	return endpoint{addr, peer}, nil
}

func (h *handler) route(dst M.Socksaddr) (endpoint, M.Socksaddr) {
	// The resolver listener has a dedicated DNS outbound, even in global mode.
	// Never send a VPN's synthetic gateway through Fake-IP reverse lookup.
	if dst.Port == 53 {
		return h.resolver, M.SocksaddrFrom(netip.MustParseAddr("127.0.0.1"), 53)
	}
	return h.data, dst
}

func (h *handler) NewConnection(ctx context.Context, c net.Conn, meta M.Metadata) error {
	defer c.Close()
	select {
	case h.tcp <- struct{}{}:
		defer func() { <-h.tcp }()
	default:
		return os.ErrInvalid
	}
	peer, dst := h.route(meta.Destination)
	upstream, err := net.DialTimeout("tcp4", peer.addr, 3*time.Second)
	if err != nil {
		return err
	}
	defer upstream.Close()
	upstream.SetWriteDeadline(time.Now().Add(5 * time.Second))
	conn, err := peer.client.DialConn(upstream, dst)
	if err != nil {
		return err
	}
	upstream.SetWriteDeadline(time.Time{})
	return bufio.CopyConn(ctx, c, conn)
}

func (h *handler) PrepareConnection(string, M.Socksaddr, M.Socksaddr, tun.DirectRouteContext, time.Duration) (tun.DirectRouteDestination, error) {
	return nil, tun.ErrDrop
}
func (h *handler) NewError(context.Context, error) {}

// The VMess datagram protocol binds one destination to one stream. A second
// destination gets a distinct authenticated stream and a distinct reply path,
// including when both names resolve to the very same upstream IP.
func (h *handler) NewPacket(_ context.Context, _ netip.AddrPort, payload *buf.Buffer, meta M.Metadata, init func(N.PacketConn) N.PacketWriter) {
	key := pair{meta.Source.AddrPort(), meta.Destination.AddrPort()}
	h.Lock()
	defer h.Unlock()
	queue := h.sessions[key]
	if queue == nil {
		if len(h.sessions) >= 768 {
			payload.Release()
			return
		}
		queue = make(chan *buf.Buffer, 32)
		h.sessions[key] = queue
		go h.relay(key, queue, init(nil), meta.Destination)
	}
	select {
	case queue <- payload:
	default:
		payload.Release()
	}
}

func (h *handler) relay(key pair, queue chan *buf.Buffer, out N.PacketWriter, original M.Socksaddr) {
	defer func() {
		h.Lock()
		delete(h.sessions, key)
		close(queue)
		h.Unlock()
		for b := range queue {
			b.Release()
		}
	}()
	peer, dst := h.route(original)
	conn, err := net.DialTimeout("tcp4", peer.addr, 3*time.Second)
	if err != nil {
		return
	}
	defer conn.Close()
	conn.SetWriteDeadline(time.Now().Add(5 * time.Second))
	relay, err := peer.client.DialPacketConn(conn, dst)
	if err != nil {
		return
	}
	idle := 2 * time.Minute
	if original.Port == 53 {
		idle = 12 * time.Second
	}
	conn.SetReadDeadline(time.Now().Add(idle))
	done := make(chan struct{})
	go func() {
		defer close(done)
		storage := make([]byte, 65535)
		for {
			n, _, err := relay.ReadFrom(storage)
			if err != nil {
				return
			}
			b := buf.NewSize(n)
			b.Write(storage[:n])
			if out.WritePacket(b, original) != nil {
				return
			}
			conn.SetReadDeadline(time.Now().Add(idle))
		}
	}()
	defer func() { conn.Close(); <-done }()
	for {
		select {
		case <-done:
			return
		case b := <-queue:
			conn.SetWriteDeadline(time.Now().Add(5 * time.Second))
			_, err := relay.WriteTo(b.Bytes(), dst.UDPAddr())
			b.Release()
			if err != nil {
				return
			}
			conn.SetReadDeadline(time.Now().Add(idle))
		}
	}
}

func run() error {
	var cfg config
	if err := json.NewDecoder(os.Stdin).Decode(&cfg); err != nil {
		return err
	}
	data, err := local(cfg.Port, cfg.Key)
	if err != nil {
		return err
	}
	dns, err := local(cfg.DNS, cfg.Resolver)
	if err != nil {
		return err
	}
	h := &handler{data: data, resolver: dns, sessions: make(map[pair]chan *buf.Buffer), tcp: make(chan struct{}, 1536)}
	opts := tun.Options{Name: "OneClash", FileDescriptor: 3, MTU: 1500, Logger: logger.NOP(),
		Inet4Address: []netip.Prefix{netip.MustParsePrefix("198.18.0.1/30")},
		Inet6Address: []netip.Prefix{netip.MustParsePrefix("fdfe:dcba:9876::1/126")}}
	dev, err := tun.New(opts)
	if err != nil {
		return err
	}
	defer dev.Close()
	stack, err := tun.NewStack("gvisor", tun.StackOptions{Context: context.Background(), Tun: dev, TunOptions: opts, Handler: h, Logger: logger.NOP(), UDPTimeout: 2 * time.Minute, ICMPTimeout: time.Second * 30})
	if err != nil {
		return err
	}
	defer stack.Close()
	if err = stack.Start(); err != nil {
		return err
	}
	fmt.Println("VPN-READY")
	select {}
}

func main() {
	if run() != nil {
		os.Exit(1)
	}
}
