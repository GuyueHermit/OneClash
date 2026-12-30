// OneClash, GPL-3.0. Part of Mihomo adapter. A provider revision is local
// to one process. A proof compares the effective member across two cores
// without returning the input, a reusable identifier or a login credential.
package adapter

import (
	"crypto/hmac"
	"crypto/sha256"
	"encoding/base64"
	"encoding/json"
)

func ocIdentified(p *Proxy, mapping map[string]any) *Proxy {
	if p.ProxyInfo().ProviderName != "" {
		// Provider filters, renaming and overrides have already run. Never
		// fall back to comparing the display name when encoding fails.
		if encoded, err := json.Marshal(mapping); err == nil {
			p.ocMember = sha256.Sum256(encoded)
		}
	}
	return p
}

func (p *Proxy) OCProof(scope string) string {
	if len(scope) != 32 || p.ocMember == ([32]byte{}) {
		return ""
	}
	mac := hmac.New(sha256.New, []byte(scope))
	mac.Write(p.ocMember[:])
	return base64.RawURLEncoding.EncodeToString(mac.Sum(nil))
}
