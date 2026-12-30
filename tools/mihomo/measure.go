// OneClash, GPL-3.0. Shared measurement implementation for both clients.
// Compiled into hub/route. Only an independent probe can use this endpoint.
package route

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"math"
	"net"
	"net/url"
	"os"
	"sort"
	"strings"
	"sync/atomic"
	"time"

	"github.com/metacubex/http"
	G "github.com/metacubex/mihomo/adapter/outboundgroup"
	"github.com/metacubex/mihomo/component/ca"
	C "github.com/metacubex/mihomo/constant"
	P "github.com/metacubex/mihomo/constant/provider"
	"github.com/metacubex/mihomo/tunnel"
)

type ocPlan struct {
	Epoch        uint64
	Names        []string
	Proofs       map[string]string
	Address      string
	Target       string
	Cap, Budget  int64
	Timeout      int
	DownloadOnly bool
}

type ocSamples struct {
	Median, Jitter                                 *float64
	Valid, Attempts, Timeouts, Failed, Interrupted int
}

type ocResult struct {
	Name         string
	Idle, Loaded ocSamples
	Delta        *float64
	Bytes, Limit int64
	Elapsed      float64
	Mbps, MiBs   *float64
	Status       string
}

type ocProgress struct {
	Item              *ocResult
	Used, Reserved    int64
	Finished, Skipped int
	End               bool
}

func ocMin(a, b int64) int64 {
	if a < b {
		return a
	}
	return b
}

func ocMedian(v []float64) *float64 {
	if len(v) == 0 {
		return nil
	}
	sort.Float64s(v)
	mid := len(v) / 2
	value := (v[(len(v)-1)/2] + v[mid]) / 2
	return &value
}

// Positive entries are elapsed milliseconds. Consecutive successes only:
// a failure, timeout or interrupted sample breaks the jitter sequence.
func ocSummary(samples []float64) ocSamples {
	var values, diffs []float64
	s := ocSamples{Attempts: len(samples)}
	for i, v := range samples {
		switch {
		case v > 0:
			s.Valid++
			values = append(values, v)
			if i > 0 && samples[i-1] > 0 {
				diffs = append(diffs, math.Abs(v-samples[i-1]))
			}
		case v == -1:
			s.Timeouts++
		case v == -2:
			s.Interrupted++
		default:
			s.Failed++
		}
	}
	s.Median, s.Jitter = ocMedian(values), ocMedian(diffs)
	return s
}

func ocURL(value string) bool {
	u, err := url.Parse(value)
	return err == nil && len(value) <= 4096 && u.Hostname() != "" && u.User == nil &&
		(u.Scheme == "https" || u.Scheme == "http") && u.Fragment == ""
}

func ocClient(p C.Proxy) (*http.Client, error) {
	tls, err := ca.GetTLSConfig(ca.Option{})
	if err != nil {
		return nil, err
	}
	transport := &http.Transport{
		DisableKeepAlives: true, DisableCompression: true, TLSClientConfig: tls,
		MaxResponseHeaderBytes: 64 << 10, TLSHandshakeTimeout: 10 * time.Second,
		DialContext: func(ctx context.Context, network, address string) (net.Conn, error) {
			var dst C.Metadata
			if err := dst.SetRemoteAddress(address); err != nil {
				return nil, err
			}
			return p.DialContext(ctx, &dst)
		},
	}
	return &http.Client{Transport: transport, CheckRedirect: func(*http.Request, []*http.Request) error { return http.ErrUseLastResponse }}, nil
}

func ocTimeout(err error) bool {
	var n net.Error
	return errors.Is(err, context.DeadlineExceeded) || (errors.As(err, &n) && n.Timeout())
}

func (plan *ocPlan) samples(ctx context.Context, client *http.Client, loaded bool) ocSamples {
	var values []float64
	for i := 0; i < 3; i++ {
		if i != 0 || loaded {
			select {
			case <-ctx.Done():
				return ocSummary(values)
			case <-time.After(120 * time.Millisecond):
			}
		}
		if ctx.Err() != nil {
			break
		}
		probe, cancel := context.WithTimeout(ctx, time.Duration(plan.Timeout)*time.Millisecond)
		req, err := http.NewRequest(http.MethodHead, plan.Target, nil)
		if err != nil {
			cancel()
			break
		}
		req.Header.Set("Cache-Control", "no-store, no-cache")
		started := time.Now()
		resp, err := client.Do(req.WithContext(probe))
		elapsed := time.Since(started)
		value := float64(0)
		switch {
		case ctx.Err() != nil:
			value = -2
		case ocTimeout(err):
			value = -1
		case err == nil && resp.StatusCode >= 200 && resp.StatusCode < 300:
			value = math.Max(.001, float64(elapsed)/float64(time.Millisecond))
		}
		if resp != nil {
			resp.Body.Close()
		}
		cancel()
		values = append(values, value)
	}
	return ocSummary(values)
}

func (plan *ocPlan) run(ctx context.Context, name string, p C.Proxy, limit int64) *ocResult {
	row := &ocResult{Name: name, Limit: limit, Status: "missing"}
	if p == nil {
		return row
	}
	client, err := ocClient(p)
	if err != nil {
		row.Status = "transport"
		return row
	}
	defer client.CloseIdleConnections()
	if !plan.DownloadOnly {
		row.Idle = plan.samples(ctx, client, false)
	}
	transfer, cancel := context.WithTimeout(ctx, 25*time.Second)
	defer cancel()
	req, err := http.NewRequest(http.MethodGet, plan.Address, nil)
	if err != nil {
		row.Status = "address"
		return row
	}
	req.Header.Set("Range", fmt.Sprintf("bytes=0-%d", limit-1))
	req.Header.Set("Cache-Control", "no-store, no-cache")
	req.Header.Set("Accept-Encoding", "identity")
	resp, err := client.Do(req.WithContext(transfer))
	if err != nil {
		row.Status = "transport"
		if ocTimeout(err) {
			row.Status = "timeout"
		}
		return row
	}
	defer resp.Body.Close()
	if resp.StatusCode != 200 && resp.StatusCode != 206 {
		row.Status = fmt.Sprintf("HTTP %d", resp.StatusCode)
		return row
	}
	if strings.Contains(strings.ToLower(resp.Header.Get("Content-Type")), "html") {
		row.Status = "html"
		return row
	}
	if resp.StatusCode == 206 && !strings.HasPrefix(strings.ToLower(resp.Header.Get("Content-Range")), "bytes 0-") {
		row.Status = "range"
		return row
	}
	load, stop := context.WithCancel(transfer)
	defer stop()
	var results chan ocSamples
	buf := make([]byte, 32<<10)
	start := time.Now()
	for row.Bytes < limit {
		n, readErr := resp.Body.Read(buf[:ocMin(int64(len(buf)), limit-row.Bytes)])
		row.Bytes += int64(n)
		if n > 0 && results == nil && !plan.DownloadOnly {
			results = make(chan ocSamples, 1)
			go func() { results <- plan.samples(load, client, true) }()
		}
		if readErr != nil {
			if readErr != io.EOF {
				err = readErr
			}
			break
		}
		if n == 0 {
			err = io.ErrNoProgress
			break
		}
	}
	elapsed := time.Since(start)
	stop()
	cancel() // do not drain an endpoint which ignored Range
	row.Elapsed = float64(elapsed) / float64(time.Millisecond)
	if results != nil {
		row.Loaded = <-results
	}
	if row.Idle.Valid >= 2 && row.Loaded.Valid >= 2 {
		value := *row.Loaded.Median - *row.Idle.Median
		row.Delta = &value
	}
	switch {
	case ocTimeout(err):
		row.Status = "timeout"
	case err != nil:
		row.Status = "incomplete"
	case row.Bytes < 128<<10 || elapsed < 250*time.Millisecond:
		row.Status = "short"
	default:
		row.Status = "ok"
		rate := float64(row.Bytes) / elapsed.Seconds()
		mbps, mibs := rate*8/1e6, rate/(1<<20)
		row.Mbps, row.MiBs = &mbps, &mibs
	}
	return row
}

var ocMeasuring atomic.Bool

func ocMeasure(w http.ResponseWriter, r *http.Request) {
	if os.Getenv("ONECLASH_PROBE") != "1" {
		http.Error(w, "probe required", 403)
		return
	}
	if !ocMeasuring.CompareAndSwap(false, true) {
		http.Error(w, "busy", 409)
		return
	}
	defer ocMeasuring.Store(false)
	var plan ocPlan
	if json.NewDecoder(io.LimitReader(r.Body, 512<<10)).Decode(&plan) != nil ||
		len(plan.Names) == 0 || len(plan.Names) > 256 || plan.Cap < 128<<10 || plan.Cap > 32<<20 ||
		plan.Budget < 128<<10 || plan.Budget > 128<<20 || plan.Timeout < 200 || plan.Timeout > 15000 ||
		!ocURL(plan.Address) || (!plan.DownloadOnly && !ocURL(plan.Target)) {
		http.Error(w, "invalid plan", 400)
		return
	}
	epoch, proxies, providers := tunnel.OCSnapshot()
	if epoch == 0 || epoch != plan.Epoch {
		http.Error(w, "stale configuration", 409)
		return
	}
	keys := map[string]C.Proxy{}
	for _, name := range plan.Names {
		if _, seen := keys[name]; seen {
			http.Error(w, "duplicate", 400)
			return
		}
		keys[name] = nil
	}
	// Resolve once, keeping the same concrete adapter for every sample. Do
	// not call URLTest, change a selector, or save results in live history.
	seen := map[string]bool{}
	add := func(key string, p C.Proxy) {
		if _, wanted := keys[key]; !wanted {
			return
		}
		if seen[key] {
			keys[key] = nil
			return
		}
		seen[key] = true
		if expected, ok := plan.Proofs[key]; ok && (expected == "" || expected != ocProof(p, r.Header.Get("X-OneClash-Scope"))) {
			return
		}
		if _, group := p.Adapter().(G.ProxyGroup); group {
			return
		}
		switch p.Type() {
		case C.Direct, C.Compatible, C.Reject, C.RejectDrop, C.Pass, C.PassRule:
			return
		}
		keys[key] = p
	}
	for name, p := range proxies {
		add(name, p)
	}
	for _, source := range providers {
		if source.VehicleType() != P.Compatible {
			for _, p := range source.Proxies() {
				add(G.OCName(p), p)
			}
		}
	}
	w.Header().Set("Content-Type", "application/x-ndjson")
	w.Header().Set("Cache-Control", "no-store")
	ctx, cancel := context.WithCancel(r.Context())
	defer cancel()
	events := json.NewEncoder(w)
	results := make(chan *ocResult, 2)
	var status ocProgress
	next, running := 0, 0
	for {
		// The scheduler alone owns the byte pool. Reserve before starting a
		// request, charge actual body bytes, then return the unused portion.
		for next < len(plan.Names) && running < cap(results) && ctx.Err() == nil {
			remaining := plan.Budget - status.Used - status.Reserved
			if remaining < 128<<10 {
				break
			}
			limit := ocMin(remaining, plan.Cap)
			name := plan.Names[next]
			status.Reserved += limit
			running++
			next++
			go func() { results <- plan.run(ctx, name, keys[name], limit) }()
		}
		if running == 0 {
			break
		}
		select {
		case <-ctx.Done():
			return
		case row := <-results:
			running--
			status.Finished++
			status.Reserved -= row.Limit
			status.Used += row.Bytes
			status.Item = row
			if events.Encode(status) != nil {
				return
			}
			if f, ok := w.(http.Flusher); ok {
				f.Flush()
			}
		}
	}
	status.Skipped = len(plan.Names) - status.Finished
	status.Item = nil
	status.End = true
	events.Encode(status)
}
