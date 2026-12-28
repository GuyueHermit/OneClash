// SPDX-License-Identifier: GPL-3.0-only
// OneClash regression for Mihomo v1.19.36. All packet I/O is in memory.
// Exercise the real TUN entry point, NAT table, DNS mapping and reply path.
package tunnel_test

import (
	"context"
	"net"
	"net/netip"
	"sync"
	"sync/atomic"
	"testing"
	"time"

	"github.com/metacubex/mihomo/adapter"
	"github.com/metacubex/mihomo/adapter/outbound"
	"github.com/metacubex/mihomo/component/resolver"
	C "github.com/metacubex/mihomo/constant"
	"github.com/metacubex/mihomo/tunnel"
)

type fakeHosts struct {
	resolver.Enhancer
	names map[netip.Addr]string
}

func (f fakeHosts) MappingEnabled() bool                      { return true }
func (f fakeHosts) FakeIPEnabled() bool                       { return true }
func (f fakeHosts) IsFakeIP(ip netip.Addr) bool               { return f.names[ip] != "" }
func (f fakeHosts) FindHostByIP(ip netip.Addr) (string, bool) { h, ok := f.names[ip]; return h, ok }

type datagram struct {
	seq  byte
	addr net.Addr
}
type input struct {
	seq    byte
	source *net.UDPAddr
	got    chan datagram
}

func (p input) Data() []byte        { return []byte{p.seq} }
func (p input) LocalAddr() net.Addr { return p.source }
func (p input) Drop()               {}
func (p input) WriteBack(b []byte, addr net.Addr) (int, error) {
	p.got <- datagram{b[0], addr}
	return len(b), nil
}

type echo struct {
	q    chan datagram
	done <-chan struct{}
}

func (e echo) ReadFrom(b []byte) (int, net.Addr, error) {
	select {
	case d := <-e.q:
		b[0] = d.seq
		return 1, d.addr, nil
	case <-e.done:
		return 0, nil, net.ErrClosed
	}
}
func (e echo) WriteTo(b []byte, a net.Addr) (int, error) {
	e.q <- datagram{b[0], a}
	return len(b), nil
}
func (echo) LocalAddr() net.Addr              { return &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1), Port: 50888} }
func (echo) Close() error                     { return nil }
func (echo) SetDeadline(time.Time) error      { return nil }
func (echo) SetReadDeadline(time.Time) error  { return nil }
func (echo) SetWriteDeadline(time.Time) error { return nil }

type testExit struct {
	*outbound.Direct
	slow, release, done chan struct{}
	once                sync.Once
	opened              atomic.Int32
}

func (a *testExit) ResolveUDP(ctx context.Context, m *C.Metadata) error {
	if m.Host == "slow.test" {
		a.once.Do(func() { close(a.slow) })
		select {
		case <-a.release:
		case <-ctx.Done():
			return ctx.Err()
		}
	}
	// Distinct origins can share a single real CDN address.
	if m.Host != "" {
		m.DstIP = netip.MustParseAddr("192.0.2.23")
	}
	return nil
}
func (a *testExit) ListenPacketContext(ctx context.Context, m *C.Metadata) (C.PacketConn, error) {
	if err := a.ResolveUDP(ctx, m); err != nil {
		return nil, err
	}
	a.opened.Add(1)
	return outbound.NewPacketConn(echo{make(chan datagram, 16), a.done}, a), nil
}

func TestOneClashUDP(t *testing.T) {
	ip := netip.MustParseAddr
	a, b, c, d := ip("198.18.0.8"), ip("198.18.0.9"), ip("fdfe:dcba:9876::8"), ip("fdfe:dcba:9876::9")
	mapper := resolver.DefaultHostMapper
	resolver.DefaultHostMapper = fakeHosts{names: map[netip.Addr]string{a: "fast.test", b: "slow.test", c: "fast.test", d: "slow.test"}}
	defer func() { resolver.DefaultHostMapper = mapper }()
	tunnel.OnRunning()
	for i, tc := range []struct {
		label      string
		mode       tunnel.TunnelMode
		tr         C.Type
		fast, slow netip.Addr
		port       uint16
		isolate    bool
	}{
		{"TUN-rule", tunnel.Rule, C.TUN, a, b, 443, true},
		{"TUN-global", tunnel.Global, C.TUN, a, b, 443, true},
		{"TUN-v6", tunnel.Rule, C.TUN, c, d, 443, true},
		{"SOCKS5", tunnel.Rule, C.SOCKS5, a, b, 443, true},
		{"ordinary-udp", tunnel.Rule, C.TUN, a, b, 3478, false},
		{"real-address", tunnel.Rule, C.TUN, ip("203.0.113.1"), ip("203.0.113.2"), 443, false},
	} {
		t.Run(tc.label, func(t *testing.T) {
			x := &testExit{Direct: outbound.NewDirect(), slow: make(chan struct{}), release: make(chan struct{}), done: make(chan struct{})}
			defer close(x.done)
			allow := sync.OnceFunc(func() { close(x.release) })
			defer allow()
			p := adapter.NewProxy(x)
			old, _, _ := tunnel.OCSnapshot()
			tunnel.UpdateProxies(map[string]C.Proxy{"GLOBAL": p, "DIRECT": p, "REJECT": adapter.NewProxy(outbound.NewReject())}, nil)
			epoch, _, _ := tunnel.OCSnapshot()
			if tunnel.OCReady(old) || !tunnel.OCReady(epoch) {
				t.Fatal("GLOBAL release must belong to the current generation")
			}
			tunnel.SetMode(tc.mode)
			src := netip.AddrPortFrom(ip("192.0.2.7"), uint16(51430+i))
			if tc.fast.Is6() {
				src = netip.AddrPortFrom(ip("2001:db8::7"), src.Port())
			}
			replies := make(chan datagram, 16)
			send := func(seq byte, addr netip.Addr) {
				tunnel.Tunnel.HandleUDPPacket(input{seq, net.UDPAddrFromAddrPort(src), replies}, &C.Metadata{
					NetWork: C.UDP, Type: tc.tr, SrcIP: src.Addr(), SrcPort: src.Port(), DstIP: addr, DstPort: tc.port,
				})
			}
			check := func(seq byte, addr netip.Addr) {
				t.Helper()
				select {
				case got := <-replies:
					if end := got.addr.(*net.UDPAddr).AddrPort(); got.seq != seq || end != netip.AddrPortFrom(addr, tc.port) {
						t.Fatalf("got %d from %s, expected %d from %s", got.seq, end, seq, addr)
					}
				case <-time.After(2 * time.Second):
					t.Fatalf("packet %d stalled", seq)
				}
			}
			send(0, tc.fast)
			check(0, tc.fast)
			if !tc.isolate {
				allow()
				send(1, tc.slow)
				select {
				case <-replies:
				case <-time.After(2 * time.Second):
					t.Fatal("second destination stalled")
				}
				if x.opened.Load() != 1 {
					t.Fatal("ordinary UDP must keep endpoint-independent NAT")
				}
				return
			}
			send(1, tc.slow)
			select {
			case <-x.slow:
			case <-time.After(2 * time.Second):
				t.Fatal("lookup did not start")
			}
			// The slow lookup cannot finish until the warm flow has replied.
			for n := byte(2); n <= 6; n++ {
				send(n, tc.fast)
			}
			for n := byte(2); n <= 6; n++ {
				check(n, tc.fast)
			}
			allow()
			check(1, tc.slow)
			send(7, tc.fast)
			check(7, tc.fast)
			if x.opened.Load() != 2 {
				t.Fatal("expected exactly one NAT session per fake HTTPS destination")
			}
		})
	}
}
