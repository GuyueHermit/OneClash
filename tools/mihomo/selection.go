// OneClash, GPL-3.0. Overlay for Mihomo v1.19.36, adapter/outboundgroup.
// Keep the provider's own names for its filters and health-check routes.
package outboundgroup

import (
	"errors"
	"strings"
	"sync/atomic"

	"github.com/metacubex/mihomo/adapter"
	"github.com/metacubex/mihomo/adapter/outbound"
	C "github.com/metacubex/mihomo/constant"
)

type ocChoice struct {
	key         string
	allowDirect bool
}

type ocSelection struct{ atomic.Pointer[ocChoice] }

var ocReject = adapter.NewProxy(outbound.NewReject())

// Escaping the closing delimiter makes (source, name) injective. A
// subscription cannot define static names using the reserved opening mark.
func OCName(proxy C.Proxy) string {
	source := proxy.ProxyInfo().ProviderName
	if source == "" {
		return proxy.Name()
	}
	return "⟦" + strings.ReplaceAll(source, "⟧", "⟧⟧") + "⟧ " + proxy.Name()
}

func ocDirect(p C.Proxy) bool {
	switch p.Type() {
	case C.Direct, C.Compatible, C.Pass, C.PassRule:
		return true
	}
	return false
}

func ocMember(proxies []C.Proxy, key string) C.Proxy {
	var found C.Proxy
	for _, p := range proxies {
		// Avoid allocating a qualified string for every member on each dial.
		if strings.HasSuffix(key, p.Name()) && OCName(p) == key {
			if found != nil {
				return nil
			}
			found = p
		}
	}
	return found
}

// Read the pin once. Use the very same proxy object that passed the check
// for this dial, even if the provider replaces its entire slice concurrently.
func (g *GroupBase) ocPinned(touch bool) C.Proxy {
	pin := g.ocPin.Load()
	if pin == nil {
		return nil
	}
	p := ocMember(g.GetProxies(touch), pin.key)
	if p == nil || (!pin.allowDirect && ocDirect(p)) {
		return ocReject
	}
	return p
}

func (g *GroupBase) OCFixed() string {
	if pin := g.ocPin.Load(); pin != nil {
		return pin.key
	}
	return ""
}

func (g *GroupBase) ocSet(name string) error {
	p := ocMember(g.GetProxies(false), name)
	if p == nil {
		return errors.New("member missing or ambiguous")
	}
	g.ocPin.Store(&ocChoice{name, ocDirect(p)})
	return nil
}

// ForceSet is also used by the controller to restore a missing choice.
// A lost proxy cannot authorize a future direct adapter.
func (g *GroupBase) ocForce(name string) {
	if name == "" {
		g.ocPin.Store(nil)
		return
	}
	g.ocPin.Store(&ocChoice{key: name})
}

func (s *Selector) Set(name string) error { return s.ocSet(name) }
func (s *Selector) ForceSet(name string)  { s.ocForce(name) }

func (s *Selector) selectedProxy(touch bool) C.Proxy {
	if p := s.ocPinned(touch); p != nil {
		return p
	}
	proxies := s.GetProxies(touch)
	if s.selected != "" {
		for _, p := range proxies {
			if p.Name() == s.selected {
				return p
			}
		}
	}
	return proxies[0]
}

func (f *Fallback) Set(name string) error { return f.ocSet(name) }
func (f *Fallback) ForceSet(name string)  { f.ocForce(name) }
func (f *Fallback) findAliveProxy(touch bool) C.Proxy {
	if p := f.ocPinned(touch); p != nil {
		return p
	}
	proxies := f.GetProxies(touch)
	for _, p := range proxies {
		if p.AliveForTestUrl(f.testUrl) {
			return p
		}
	}
	return proxies[0]
}

func (u *URLTest) Set(name string) error { return u.ocSet(name) }
func (u *URLTest) ForceSet(name string) {
	u.ocForce(name)
	u.fastSingle.Reset()
}
