// OneClash, GPL-3.0. Aggregates live only for the lifetime of this core.
// Bind once per flow, before the first byte. No addresses, UUIDs or rules.
package statistic

import (
	"strings"
	"sync"
	"sync/atomic"
)

type ocKey struct {
	Epoch               uint64
	Node, Provider, App string
}

type ocCount struct {
	down, up atomic.Int64
}

type ocShare struct {
	ocKey
	Down, Up int64
}

var OCEpoch atomic.Uint64
var ocLock sync.Mutex
var ocCounts = make(map[ocKey]*ocCount)

func ocLabel(s string) string {
	if len(s) > 384 || strings.ContainsAny(s, "\r\n\x00") || strings.Contains(s, "://") {
		return ""
	}
	return s
}
func ocMeter(info *TrackerInfo) *ocCount {
	key := ocKey{Epoch: OCEpoch.Load()}
	if len(info.Chain) > 0 && len(info.ProviderChain) == len(info.Chain) {
		key.Node = ocLabel(info.Chain[0])
		key.Provider = ocLabel(info.ProviderChain[0])
		if key.Provider == "" && info.ProviderChain[0] != "" {
			key.Node = ""
		}
	}
	if info.Metadata != nil {
		name := info.Metadata.Process
		if !strings.ContainsAny(name, "/\\") {
			key.App = ocLabel(name)
		}
	}
	ocLock.Lock()
	defer ocLock.Unlock()
	if meter := ocCounts[key]; meter != nil {
		return meter
	}
	if len(ocCounts) >= 2048 {
		key = ocKey{}
		if meter := ocCounts[key]; meter != nil {
			return meter
		}
	}
	meter := new(ocCount)
	ocCounts[key] = meter
	return meter
}

func ocReadUsage() []ocShare {
	ocLock.Lock()
	defer ocLock.Unlock()
	data := make([]ocShare, 0, len(ocCounts))
	for key, count := range ocCounts {
		down, up := count.down.Load(), count.up.Load()
		if down > 0 || up > 0 {
			data = append(data, ocShare{key, down, up})
		}
	}
	return data
}
