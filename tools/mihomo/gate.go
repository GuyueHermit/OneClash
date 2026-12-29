// OneClash, GPL-3.0. Overlay for Mihomo v1.19.36, tunnel.
package tunnel

import (
	C "github.com/metacubex/mihomo/constant"
	P "github.com/metacubex/mihomo/constant/provider"
)

// Protected by the same lock as the proxy map. An old acknowledgement
// cannot release the replacement GLOBAL, including a custom automatic group.
var ocEpoch, ocReady uint64

func OCSnapshot() (uint64, map[string]C.Proxy, map[string]P.ProxyProvider) {
	configMux.RLock()
	defer configMux.RUnlock()
	return ocEpoch, proxies, providers
}

func OCReady(epoch uint64) bool {
	configMux.Lock()
	defer configMux.Unlock()
	if Status() != Running || epoch == 0 || ocEpoch != epoch || proxies["GLOBAL"] == nil {
		return false
	}
	ocReady = epoch
	return true
}

func ocGlobal() C.Proxy {
	configMux.RLock()
	defer configMux.RUnlock()
	if ocReady != ocEpoch || ocReady == 0 {
		return proxies["REJECT"]
	}
	return proxies["GLOBAL"]
}
