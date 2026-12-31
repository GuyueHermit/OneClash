// Build this file on its own. It uses only the Go standard library.
package main

import (
	"bufio"
	"encoding/json"
	"fmt"
	"os"
)

var id, version, fault string

type request struct {
	JSONRPC string
	ID      int
	Method  string
	Params  struct {
		Generation string
		Data       struct{ Protocol, Listen, Target int }
	}
}

func main() {
	if len(os.Args) != 2 || os.Args[1] != "--stdio" {
		os.Exit(2)
	}
	in := bufio.NewScanner(os.Stdin)
	in.Buffer(make([]byte, 4096), 16384)
	enc := json.NewEncoder(os.Stdout)
	var generation string
	for i, method := range []string{"hello", "prepare", "close"} {
		var r request
		if !in.Scan() || json.Unmarshal(in.Bytes(), &r) != nil || r.JSONRPC != "2.0" ||
			r.ID != i+1 || r.Method != method || len(r.Params.Generation) != 64 {
			os.Exit(1)
		}
		data := r.Params.Data
		if i == 0 {
			generation = r.Params.Generation
		}
		if generation != r.Params.Generation {
			os.Exit(1)
		}
		result := map[string]any{"generation": generation}
		switch method {
		case "hello":
			if data.Protocol != 1 {
				os.Exit(1)
			}
			result["protocol"], result["capability"] = 1, "loopback-http-v1"
			result["engineId"], result["adapterId"] = id, id+"-rpc"
			result["version"], result["adapterVersion"] = version, "v1.0.0"
		case "prepare":
			if data.Listen < 1024 || data.Target < 1024 || data.Listen > 65535 || data.Target > 65535 || data.Listen == data.Target {
				os.Exit(1)
			}
			result["config"] = fmt.Sprintf("FORWARD %d VIA %d", data.Listen, data.Target)
		case "close":
			result["closed"] = true
		}
		if fault == "order" {
			r.ID++
		}
		if err := enc.Encode(map[string]any{"jsonrpc": "2.0", "id": r.ID, "result": result}); err != nil {
			os.Exit(1)
		}
	}
}
