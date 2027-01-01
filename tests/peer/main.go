// Command peer is a test-only, loopback-only WireGuard HTTP receiver.
// It uses the existing upstream in-memory netstack. No OS adapter, route,
// forwarding, external DNS, private API or configuration file is used.
package main

import (
	"bufio"
	"crypto/tls"
	"encoding/base64"
	"encoding/hex"
	"fmt"
	"io"
	"net"
	"net/http"
	"net/netip"
	"os"
	"regexp"
	"strings"
	"sync"
	"time"

	virtual "github.com/metacubex/tailscale-wireguard-go/tun"
	"github.com/metacubex/tailscale-wireguard-go/tun/netstack"
	"github.com/metacubex/wireguard-go/conn"
	"github.com/metacubex/wireguard-go/device"
	wgtun "github.com/metacubex/wireguard-go/tun"
)

var local = netip.MustParseAddr("127.0.0.1")

// The upstream in-memory TUN has a distinct event type.
type memoryNIC struct {
	virtual.Device
}

func (n memoryNIC) Events() <-chan wgtun.Event {
	out := make(chan wgtun.Event, 1)
	go func() {
		defer close(out)
		for e := range n.Device.Events() {
			switch e {
			case virtual.EventUp:
				out <- wgtun.EventUp
			case virtual.EventDown:
				out <- wgtun.EventDown
			}
		}
	}()
	return out
}

type loopback struct {
	mu     sync.Mutex
	port   uint16
	socket *net.UDPConn
}

func (b *loopback) Open(port uint16) ([]conn.ReceiveFunc, uint16, error) {
	b.mu.Lock()
	defer b.mu.Unlock()
	if b.socket != nil || (port != 0 && port != b.port) {
		return nil, 0, net.ErrClosed
	}
	s, err := net.ListenUDP("udp4", net.UDPAddrFromAddrPort(netip.AddrPortFrom(local, b.port)))
	if err != nil {
		return nil, 0, err
	}
	b.socket = s
	return []conn.ReceiveFunc{func(p [][]byte, sizes []int, eps []conn.Endpoint) (int, error) {
		n, src, err := s.ReadFromUDPAddrPort(p[0])
		if err != nil {
			return 0, err
		}
		if src.Addr() != local {
			return 0, nil
		}
		eps[0] = &conn.StdNetEndpoint{AddrPort: src}
		sizes[0] = n
		return 1, nil
	}}, b.port, nil
}
func (b *loopback) Close() error {
	b.mu.Lock()
	defer b.mu.Unlock()
	if b.socket == nil {
		return nil
	}
	err := b.socket.Close()
	b.socket = nil
	return err
}
func (*loopback) BatchSize() int                              { return 1 }
func (*loopback) SetMark(uint32) error                        { return nil }
func (*loopback) ParseEndpoint(string) (conn.Endpoint, error) { return nil, net.ErrClosed }
func (b *loopback) Send(p [][]byte, dest conn.Endpoint) error {
	b.mu.Lock()
	s := b.socket
	b.mu.Unlock()
	ep, ok := dest.(*conn.StdNetEndpoint)
	if !ok || ep.Addr() != local || s == nil {
		return net.ErrClosed
	}
	for _, data := range p {
		if _, err := s.WriteToUDPAddrPort(data, ep.AddrPort); err != nil {
			return err
		}
	}
	return nil
}
func check(err error) {
	if err != nil {
		os.Exit(1)
	}
}
func key(value string) string {
	raw, err := base64.StdEncoding.DecodeString(value)
	if err != nil || len(raw) != 32 {
		os.Exit(2)
	}
	return hex.EncodeToString(raw)
}
func main() {
	r := bufio.NewReader(io.LimitReader(os.Stdin, 16384))
	var port, target, health uint16
	var secret, pub, psk, cert, pem string
	_, err := fmt.Fscanln(r, &port, &target, &health, &secret, &pub, &psk, &cert, &pem)
	check(err)
	if port < 1024 || target < 1024 || health < 1024 {
		os.Exit(2)
	}
	address := netip.MustParseAddr("10.72.0.1")
	virtualHealth := netip.MustParseAddr("10.73.0.1")
	tun, stack, err := netstack.CreateNetTUN([]netip.Addr{address, virtualHealth}, nil, 1380)
	check(err)
	dev := device.NewDevice(memoryNIC{tun}, &loopback{port: port}, device.NewLogger(device.LogLevelSilent, ""), 2)
	defer dev.Close()
	check(dev.IpcSet("private_key=" + key(secret) + "\npublic_key=" + key(pub) + "\npreshared_key=" + key(psk) + "\nallowed_ip=10.72.0.2/32\n"))
	check(dev.Up())
	ln, err := stack.ListenTCPAddrPort(netip.AddrPortFrom(address, target))
	check(err)
	defer ln.Close()
	path := regexp.MustCompile("^/route/[0-9a-zA-Z_-]{1,64}/chunk/4096$")
	server := &http.Server{ReadTimeout: 5 * time.Second, WriteTimeout: 5 * time.Second, MaxHeaderBytes: 4096,
		Handler: http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
			if r.Method != http.MethodGet || !path.MatchString(r.URL.Path) {
				w.WriteHeader(403)
				return
			}
			fmt.Println(strings.TrimPrefix(r.URL.Path, "/route/"))
			w.Header().Set("Content-Length", "4096")
			w.Header().Set("Connection", "close")
			_, _ = io.WriteString(w, strings.Repeat("a", 4096))
		})}
	go func() { _ = server.Serve(ln) }()
	// The health URL is a second address inside the in-memory NIC.
	der, err := base64.StdEncoding.DecodeString(cert)
	check(err)
	raw, err := base64.StdEncoding.DecodeString(pem)
	check(err)
	pair, err := tls.X509KeyPair(der, raw)
	check(err)
	checks, err := stack.ListenTCPAddrPort(netip.AddrPortFrom(virtualHealth, health))
	check(err)
	defer checks.Close()
	healthServer := &http.Server{ReadTimeout: 5 * time.Second, WriteTimeout: 5 * time.Second, MaxHeaderBytes: 4096,
		Handler: http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
			if (r.Method != http.MethodHead && r.Method != http.MethodGet) || r.URL.Path != "/generate_204" {
				w.WriteHeader(403)
				return
			}
			fmt.Println("health")
			w.WriteHeader(204)
		})}
	go func() {
		_ = healthServer.Serve(tls.NewListener(checks, &tls.Config{Certificates: []tls.Certificate{pair}, MinVersion: tls.VersionTLS12}))
	}()
	fmt.Println("ready")
	_, _ = r.ReadByte()
}
