// SPDX-License-Identifier: GPL-3.0-only
// OneClash addition to the pinned MetaCubeX/gVisor TCP implementation.
package tcp

import (
	"github.com/metacubex/gvisor/pkg/tcpip/header"
	"github.com/metacubex/gvisor/pkg/tcpip/seqnum"
)

// The ordinary LISTEN path has priority. A transparent TUN uses a Forwarder
// instead, so packets for the same tuple otherwise stop at TIME_WAIT until
// expiry. The caller has already checked the new remote sequence number.
//
// +checklocks:e.mu
func (e *Endpoint) oneClashReopen(s *segment) func() {
	f := e.oneClashForwarder
	if f == nil || e.EndpointState() != StateTimeWait || !s.csumValid ||
		s.id != e.ID || e.boundNICID != s.pkt.NICID || e.NetProto != s.pkt.NetworkProtocolNumber ||
		s.flags&^(header.TCPFlagCwr|header.TCPFlagEce) != header.TCPFlagSyn || s.payloadSize() != 0 {
		return nil
	}
	if e.SendTSOk {
		opts := parseSynSegmentOptions(s)
		if !opts.TS || seqnum.Value(opts.TSVal).LessThan(seqnum.Value(e.recentTimestamp())) {
			return nil
		}
	}
	// Keep TIME_WAIT if the server's next initial sequence number could
	// overlap data from the previous response. Do not change timers.
	if !e.snd.SndNxt.LessThan(generateSecureISN(s.id, e.stack.Clock(), e.protocol.seqnumSecret)) {
		return nil
	}
	// handleTimeWait closes and unregisters the old endpoint, releases its
	// lock, then runs this callback. We own exactly one queued reference.
	// Handshake, concurrency limits and forwarding policy run anew.
	return func() {
		defer s.DecRef()
		f.HandlePacket(s.id, s.pkt)
	}
}
