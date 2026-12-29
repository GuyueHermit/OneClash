// SPDX-License-Identifier: GPL-3.0-only
// Test real short-lived TCP connections across two in-memory IP stacks.
// Run this file alone in the upstream module or via Build-Mihomo.ps1 -Check.
// Neither stack has an OS interface. Only the peer can receive these packets.
package tunnel_test

import (
	"context"
	"io"
	"net"
	"sync/atomic"
	"testing"
	"time"

	"github.com/metacubex/gvisor/pkg/tcpip"
	"github.com/metacubex/gvisor/pkg/tcpip/adapters/gonet"
	"github.com/metacubex/gvisor/pkg/tcpip/header"
	"github.com/metacubex/gvisor/pkg/tcpip/link/pipe"
	"github.com/metacubex/gvisor/pkg/tcpip/network/ipv4"
	"github.com/metacubex/gvisor/pkg/tcpip/network/ipv6"
	"github.com/metacubex/gvisor/pkg/tcpip/stack"
	"github.com/metacubex/gvisor/pkg/tcpip/transport/tcp"
	"github.com/metacubex/gvisor/pkg/waiter"
)

func TestOneClashTCP(t *testing.T) {
	for _, v6 := range []bool{false, true} {
		name := "IPv4"
		if v6 {
			name = "IPv6"
		}
		t.Run(name+"/Forwarder", func(t *testing.T) { checkReuse(t, v6, true) })
		t.Run(name+"/Listener", func(t *testing.T) { checkReuse(t, v6, false) })
	}
}

func checkReuse(t *testing.T, v6, forward bool) {
	protocol, subnet := ipv4.ProtocolNumber, header.IPv4EmptySubnet
	src := tcpip.AddrFrom4([4]byte{192, 0, 2, 1})
	dst := tcpip.AddrFrom4([4]byte{192, 0, 2, 2})
	if v6 {
		protocol, subnet = ipv6.ProtocolNumber, header.IPv6EmptySubnet
		src = tcpip.AddrFrom16([16]byte{0x20, 1, 0x0d, 0xb8, 15: 1})
		dst = tcpip.AddrFrom16([16]byte{0x20, 1, 0x0d, 0xb8, 15: 2})
	}
	setup := func(link stack.LinkEndpoint, addr tcpip.Address) *stack.Stack {
		s := stack.New(stack.Options{
			NetworkProtocols:   []stack.NetworkProtocolFactory{ipv4.NewProtocol, ipv6.NewProtocol},
			TransportProtocols: []stack.TransportProtocolFactory{tcp.NewProtocol},
		})
		t.Cleanup(func() { s.Close(); s.Wait() })
		if err := s.CreateNIC(1, link); err != nil {
			t.Fatal(err)
		}
		address := tcpip.ProtocolAddress{Protocol: protocol, AddressWithPrefix: addr.WithPrefix()}
		if err := s.AddProtocolAddress(1, address, stack.AddressProperties{}); err != nil {
			t.Fatal(err)
		}
		s.SetRouteTable([]tcpip.Route{{Destination: subnet, NIC: 1}})
		return s
	}
	left, right := pipe.New("", "", 1500)
	client, server := setup(left, src), setup(right, dst)
	remote := tcpip.FullAddress{NIC: 1, Addr: dst, Port: 80}
	const live = 40001
	var served, forwarded atomic.Int32
	// The server closes first on each short request so that its endpoint
	// (the transparent TUN side) enters TIME_WAIT. Keep another stream open.
	serve := func(c net.Conn) {
		defer c.Close()
		c.SetDeadline(time.Now().Add(15 * time.Second))
		number := byte(served.Add(1))
		var b [1]byte
		for {
			if _, err := io.ReadFull(c, b[:]); err != nil {
				return
			}
			if _, err := c.Write([]byte{number, b[0]}); err != nil || number != 1 {
				return
			}
		}
	}
	f := tcp.NewForwarder(server, 0, 1024, func(req *tcp.ForwarderRequest) {
		forwarded.Add(1)
		var queue waiter.Queue
		ep, err := req.CreateEndpoint(&queue)
		req.Complete(err != nil)
		if err == nil {
			serve(gonet.NewTCPConn(&queue, ep))
		}
	})
	server.SetTransportProtocolHandler(tcp.ProtocolNumber, f.HandlePacket)
	if !forward {
		// A normal listener must retain priority, including on reopen.
		listener, err := gonet.ListenTCP(server, remote, protocol)
		if err != nil {
			t.Fatal(err)
		}
		defer listener.Close()
		go func() {
			for {
				c, err := listener.Accept()
				if err != nil {
					return
				}
				go serve(c)
			}
		}()
	}
	dial := func(port uint16) *gonet.TCPConn {
		t.Helper()
		ctx, cancel := context.WithTimeout(context.Background(), 2*time.Second)
		defer cancel()
		local := tcpip.FullAddress{NIC: 1, Addr: src, Port: port}
		c, err := gonet.DialTCPWithBind(ctx, client, local, remote, protocol)
		if err != nil {
			t.Fatalf("source %d, served %d, forwarder called %d: %v", port, served.Load(), forwarded.Load(), err)
		}
		return c
	}
	exchange := func(c net.Conn, connection, request byte) {
		t.Helper()
		c.SetDeadline(time.Now().Add(2 * time.Second))
		if _, err := c.Write([]byte{request}); err != nil {
			t.Fatal(err)
		}
		var reply [2]byte
		if _, err := io.ReadFull(c, reply[:]); err != nil || reply != [2]byte{connection, request} {
			t.Fatalf("want stream %d request %d, got %v, %v", connection, request, reply, err)
		}
	}
	stream := dial(live)
	defer stream.Close()
	exchange(stream, 1, 0)
	ports := []uint16{40000, 40002, 40000, 40000, 40002}
	for i, port := range ports {
		c := dial(port)
		exchange(c, byte(i+2), byte(i))
		var tail [1]byte
		n, err := c.Read(tail[:])
		c.Close()
		if n != 0 || err != io.EOF {
			t.Fatalf("expected EOF on %d, got %d, %v", port, n, err)
		}
		id := stack.TransportEndpointID{LocalAddress: dst, LocalPort: remote.Port, RemoteAddress: src, RemotePort: port}
		for deadline := time.Now().Add(2 * time.Second); ; {
			ep, ok := server.FindTransportEndpoint(protocol, tcp.ProtocolNumber, id, 1).(*tcp.Endpoint)
			if ok && tcp.EndpointState(ep.State()) == tcp.StateTimeWait {
				break
			}
			if time.Now().After(deadline) {
				t.Fatalf("source %d never reached TIME_WAIT", port)
			}
			time.Sleep(time.Millisecond)
		}
		time.Sleep(30 * time.Millisecond)
		exchange(stream, 1, byte(i+1))
	}
	want := int32(len(ports) + 1)
	if served.Load() != want || (forward && forwarded.Load() != want) || (!forward && forwarded.Load() != 0) {
		t.Fatalf("served=%d forwarded=%d", served.Load(), forwarded.Load())
	}
}
