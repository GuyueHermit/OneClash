// Demonstration TCP forwarder. The only possible peer is the fixed local
// HTTP proxy chosen by the user, including when the client speaks SOCKS5.
package main

import (
	"bufio"
	"encoding/binary"
	"fmt"
	"io"
	"net"
	"net/http"
	"os"
	"strconv"
	"time"
)

var version string

func local(n int) string { return "127.0.0.1:" + strconv.Itoa(n) }

func main() {
	if len(os.Args) == 2 && os.Args[1] == "--version" {
		fmt.Println(version)
		return
	}
	if len(os.Args) != 3 || os.Args[2] != "input.cfg" {
		os.Exit(2)
	}
	source, err := os.ReadFile("input.cfg")
	var listen, target int
	n, scan := fmt.Sscanf(string(source), "FORWARD %d VIA %d", &listen, &target)
	if err != nil || scan != nil || n != 2 || string(source) != fmt.Sprintf("FORWARD %d VIA %d", listen, target) ||
		listen == target || listen < 1024 || target < 1024 || listen > 65535 || target > 65535 {
		os.Exit(2)
	}
	if os.Args[1] == "--check" {
		return
	}
	if os.Args[1] != "--serve" {
		os.Exit(2)
	}
	server, err := net.Listen("tcp4", local(listen))
	if err != nil {
		os.Exit(1)
	}
	defer server.Close()
	for {
		c, err := server.Accept()
		if err != nil {
			return
		}
		go relay(c, target)
	}
}

func relay(c net.Conn, port int) {
	defer c.Close()
	c.SetDeadline(time.Now().Add(15 * time.Second))
	in := bufio.NewReader(c)
	first, err := in.Peek(1)
	if err != nil {
		return
	}
	socks := first[0] == 5
	var dest string
	if socks {
		var hdr [4]byte
		if _, err = io.ReadFull(in, hdr[:3]); err != nil || hdr[1] != 1 || hdr[2] != 0 {
			return
		}
		c.Write([]byte{5, 0})
		if _, err = io.ReadFull(in, hdr[:]); err != nil || hdr[0] != 5 || hdr[1] != 1 || hdr[2] != 0 {
			return
		}
		size := map[byte]int{1: 4, 4: 16}[hdr[3]]
		if hdr[3] == 3 {
			n, err := in.ReadByte()
			if err != nil {
				return
			}
			size = int(n)
		}
		if size == 0 {
			return
		}
		b := make([]byte, size+2)
		if _, err = io.ReadFull(in, b); err != nil {
			return
		}
		host := net.IP(b[:size]).String()
		if hdr[3] == 3 {
			host = string(b[:size])
			for _, r := range host {
				if !(r >= '0' && r <= '9' || r >= 'a' && r <= 'z' || r >= 'A' && r <= 'Z' || r == '-' || r == '.') {
					return
				}
			}
		}
		dest = net.JoinHostPort(host, strconv.Itoa(int(binary.BigEndian.Uint16(b[size:]))))
	}
	out, err := net.DialTimeout("tcp4", local(port), 3*time.Second)
	if err != nil {
		return
	}
	defer out.Close()
	out.SetDeadline(time.Now().Add(15 * time.Second))
	reply := bufio.NewReader(out)
	if socks {
		fmt.Fprintf(out, "CONNECT %s HTTP/1.1\r\nHost: %s\r\n\r\n", dest, dest)
		resp, err := http.ReadResponse(reply, &http.Request{Method: "CONNECT"})
		if err != nil || resp.StatusCode != 200 {
			return
		}
		c.Write([]byte{5, 0, 0, 1, 127, 0, 0, 1, 0, 0})
	}
	go func() {
		io.Copy(out, in)
		out.(*net.TCPConn).CloseWrite()
	}()
	io.Copy(c, reply)
}
