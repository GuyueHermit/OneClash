// OneClash, GPL-3.0. Authenticated routes for Mihomo v1.19.36, hub/route.
package route

import (
	"github.com/metacubex/chi/render"
	"github.com/metacubex/http"
	G "github.com/metacubex/mihomo/adapter/outboundgroup"
	C "github.com/metacubex/mihomo/constant"
	P "github.com/metacubex/mihomo/constant/provider"
	"github.com/metacubex/mihomo/tunnel"
)

func ocProof(p C.Proxy, scope string) string {
	if m, ok := p.(interface{ OCProof(string) string }); ok {
		return m.OCProof(scope)
	}
	return ""
}

type ocNode struct {
	Proof  string   `json:"proof,omitempty"`
	Type   string   `json:"type,omitempty"`
	Source string   `json:"source,omitempty"`
	Now    string   `json:"now,omitempty"`
	Fixed  string   `json:"fixed,omitempty"`
	All    []string `json:"all,omitempty"`
	Hidden bool     `json:"hidden,omitempty"`
	Delay  uint16   `json:"delay,omitempty"`
}

func ocController(w http.ResponseWriter, r *http.Request) {
	// Both the API and the mixed listener start before rule providers.
	// An accepted socket during Inner still cannot carry client traffic.
	if tunnel.Status() != tunnel.Running {
		http.Error(w, "engine initializing", http.StatusConflict)
		return
	}
	if r.Method == "GET" && r.URL.Query().Get("ready") == "1" {
		render.NoContent(w, r)
		return
	}
	epoch, proxies, providers := tunnel.OCSnapshot()
	if r.Method == "POST" {
		var req struct {
			Epoch      uint64
			Group, Pin string
		}
		if render.DecodeJSON(r.Body, &req) != nil || req.Epoch != epoch || epoch == 0 {
			http.Error(w, "stale configuration", http.StatusConflict)
			return
		}
		if req.Group != "" {
			p := proxies[req.Group]
			if p == nil || req.Pin == "" {
				http.Error(w, "invalid pin", 400)
				return
			}
			selector, ok := p.Adapter().(G.SelectAble)
			if !ok {
				http.Error(w, "not selectable", 400)
				return
			}
			selector.ForceSet(req.Pin)
		} else if !tunnel.OCReady(epoch) {
			http.Error(w, "stale configuration", http.StatusConflict)
			return
		}
		render.NoContent(w, r)
		return
	}
	full := r.URL.Query().Get("full") == "1"
	nodes := make(map[string]ocNode)
	versions := make(map[string]uint32)
	pending := 0
	weight, edges := 0, 0
	add := func(key string, p C.Proxy) bool {
		if _, duplicate := nodes[key]; duplicate {
			return false
		}
		node := ocNode{}
		if full {
			node.Type = p.Type().String()
			node.Source = p.ProxyInfo().ProviderName
			if node.Source != "" {
				node.Proof = ocProof(p, r.Header.Get("X-OneClash-Scope"))
			}
			if history := p.DelayHistory(); len(history) != 0 {
				node.Delay = history[len(history)-1].Delay
			}
		}
		if g, group := p.Adapter().(G.ProxyGroup); group {
			node.Now = g.Now()
			if pin, ok := g.(interface{ OCFixed() string }); ok {
				node.Fixed = pin.OCFixed()
			}
			if full {
				node.Hidden = g.Hidden()
				for _, member := range g.Proxies() {
					name := G.OCName(member)
					weight += len(name) + 4
					edges++
					if weight > 16<<20 || edges > 300000 {
						return false
					}
					node.All = append(node.All, name)
				}
			}
		} else if !full {
			return true
		}
		weight += len(key) + len(node.Proof) + len(node.Source) + len(node.Now) + len(node.Fixed) + 80
		if weight > 16<<20 || len(nodes) >= 50000 {
			return false
		}
		nodes[key] = node
		return true
	}
	for name, p := range providers {
		if p.VehicleType() == P.Compatible {
			continue
		}
		versions[name] = p.Version()
		if p.VehicleType() == P.HTTP && p.Count() == 0 && versions[name] == 0 {
			pending++
		}
		if full {
			for _, n := range p.Proxies() {
				if !add(G.OCName(n), n) {
					http.Error(w, "catalog limit or duplicate", 422)
					return
				}
			}
		}
	}
	for name, p := range proxies {
		if !add(name, p) {
			http.Error(w, "catalog limit or duplicate", 422)
			return
		}
	}
	// A provider can finish updating while we are assembling the directory.
	// Discard that sample instead of returning two incompatible snapshots.
	for name, v := range versions {
		if providers[name].Version() != v {
			http.Error(w, "provider changed", 409)
			return
		}
	}
	render.JSON(w, r, render.M{"epoch": epoch, "nodes": nodes, "versions": versions, "pending": pending})
}
