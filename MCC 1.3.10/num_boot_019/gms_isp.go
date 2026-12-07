package main

import (
	"bytes"
	"crypto/sha256"
	"encoding/binary"
	"fmt"
)

// Host-side packet/state logic for the original GMS updater's enum14 path.
// Evidence: research/isp/GMS_UPDATER_ISP_PROFILE_STATIC.json. This file has no
// HID/OS calls. The GUI supplies a held session bound to the intended GMS;
// the shared ROM family identity alone does not establish board association.
const (
	gmsISPPayloadBytes = 64
	gmsISPImageBytes   = 65536
	gmsISPBlockCount   = gmsISPImageBytes / gmsISPPayloadBytes
)

type gmsISPActionKind uint8

const (
	gmsISPSet64 gmsISPActionKind = iota + 1
	gmsISPGet64
	gmsISPWait
)

type gmsISPStage uint8

const (
	gmsISPProbe gmsISPStage = iota
	gmsISPProbeWait
	gmsISPProbeRead
	gmsISPOptionsWait
	gmsISPOptionsNOP
	gmsISPStart
	gmsISPStartWait
	gmsISPStartRead
	gmsISPFlashWait
	gmsISPStream
	gmsISPStreamWait
	gmsISPFeedback
	gmsISPReturn
	gmsISPDone
	gmsISPFailed
)

type gmsISPAction struct {
	Token       uint32
	Kind        gmsISPActionKind
	Payload     [gmsISPPayloadBytes]byte
	WaitMS      uint32
	Block       int
	Description string
}

type gmsISPReceipt struct {
	ImageSHA256            string
	ExpectedSUM16          uint16
	DeviceSUM16            uint16
	BytesAcceptedByHostAPI int
	ROMFamilyConfirmed     bool
	SUM16Matched           bool
	ByteVerified           bool
	ReturnCommandAccepted  bool
	StopDeferred           bool
	ProgramOutcomeUnknown  bool
	PhysicalBoardBound     bool
}

type gmsISPCandidatePlan struct {
	stage     gmsISPStage
	image     []byte
	block     int
	token     uint32
	pending   bool
	started   bool
	stop      bool
	lastError error
	receipt   gmsISPReceipt
	options   [4]byte
}

func gmsChecksumLE16(image []byte) uint16 {
	var sum uint32
	for i := 0; i < len(image); i += 2 {
		word := uint16(image[i])
		if i+1 < len(image) {
			word |= uint16(image[i+1]) << 8
		}
		sum += uint32(word)
	}
	return uint16(sum)
}

func gmsISPCommand(op byte) (p [gmsISPPayloadBytes]byte) {
	p[0], p[1], p[2] = op, 0xaa, 0x55
	return
}

func gmsValidateROMIdentity(p []byte) error {
	if len(p) != gmsISPPayloadBytes || !bytes.Equal(p[:4], []byte{1, 0xaa, 0x55, 0}) ||
		!bytes.Equal(p[8:12], []byte{0x20, 3, 0, 0}) {
		return fmt.Errorf("GMS ROM: expected enum14 CMD01 identity 20 03 00 00 in a 64-byte reply")
	}
	return nil
}

func gmsValidateROMVersion(p []byte) error {
	_, err := gmsOriginalPlainOptions(p)
	return err
}

func gmsOriginalPlainOptions(p []byte) ([4]byte, error) {
	var options [4]byte
	if err := gmsValidateROMIdentity(p); err != nil {
		return options, err
	}
	// Original selected family14/plain mode0 rejects this exact marker,
	// preserves the two low bytes and clears only the two upper bytes.
	// Evidence: original4198CC..41994F mode0 branch, selected for the plain
	// MEDVED image. The factory updater package selects its separate mode1.
	if p[14] == 0x55 && p[15] == 0xaa {
		return options, fmt.Errorf("GMS original updater rejects CMD01 marker55 AA at bytes14..15")
	}
	options[0], options[1] = p[12], p[13]
	return options, nil
}

func gmsValidateProgramAck(p []byte) error {
	if len(p) != gmsISPPayloadBytes || !bytes.Equal(p[:8], []byte{5, 0xaa, 0x55, 0, 0xfa, 0xfa, 0xfa, 0xfa}) {
		return fmt.Errorf("GMS ROM: wrong CMD05 acknowledgement/header")
	}
	return nil
}

func newGMSISPCandidatePlan(image []byte) (*gmsISPCandidatePlan, error) {
	if len(image) != gmsISPImageBytes {
		return nil, fmt.Errorf("GMS candidate requires exactly 65536 image bytes")
	}
	owned := append([]byte(nil), image...)
	return &gmsISPCandidatePlan{image: owned, token: 1, receipt: gmsISPReceipt{
		ImageSHA256: fmt.Sprintf("%x", sha256.Sum256(owned)), ExpectedSUM16: gmsChecksumLE16(owned),
	}}, nil
}

func newGMSPlanFromFreshPreflight(image, preflight []byte) (*gmsISPCandidatePlan, error) {
	// Preparation has just read CMD01 on this operation's held ROM handle.
	// Validate and consume that owned reply instead of submitting CMD01 twice.
	plan, err := newGMSISPCandidatePlan(image)
	if err != nil {
		return nil, err
	}
	if plan.options, err = gmsOriginalPlainOptions(preflight); err != nil {
		return nil, err
	}
	plan.receipt.ROMFamilyConfirmed = true
	plan.stage = gmsISPOptionsWait
	return plan, nil
}

func (s *gmsISPCandidatePlan) RequestStop()           { s.stop = true }
func (s *gmsISPCandidatePlan) Receipt() gmsISPReceipt { return s.receipt }
func (s *gmsISPCandidatePlan) Done() bool             { return s.stage == gmsISPDone }

func (s *gmsISPCandidatePlan) fail(err error) error {
	s.lastError, s.stage, s.pending = err, gmsISPFailed, false
	if s.started && !s.receipt.SUM16Matched {
		s.receipt.ProgramOutcomeUnknown = true
	}
	return err
}

// Action returns owned bytes and a correlation token. It performs no I/O.
// Accept must be called once after the caller has completed that exact action.
// The Windows adapter executes actions only through the held bound session.
func (s *gmsISPCandidatePlan) Action() (gmsISPAction, error) {
	if s.stage == gmsISPFailed {
		return gmsISPAction{}, s.lastError
	}
	if s.stage == gmsISPDone {
		return gmsISPAction{}, fmt.Errorf("GMS candidate plan already complete")
	}
	if s.pending {
		return gmsISPAction{}, fmt.Errorf("GMS action already issued; completion required before another action")
	}
	if s.stop && !s.started && !s.pending {
		return gmsISPAction{}, s.fail(fmt.Errorf("STOP before CMD05; program not requested"))
	}
	a := gmsISPAction{Token: s.token, Block: -1}
	switch s.stage {
	case gmsISPProbe:
		a.Kind, a.Payload, a.Description = gmsISPSet64, gmsISPCommand(1), "CMD01 enum14"
	case gmsISPProbeWait:
		a.Kind, a.WaitMS = gmsISPWait, 20
	case gmsISPProbeRead:
		a.Kind, a.Description = gmsISPGet64, "CMD01 identity/options"
	case gmsISPOptionsWait:
		// Two original40E250(10) calls, each Sleep10 plus timed10ms.
		a.Kind, a.WaitMS = gmsISPWait, 40
	case gmsISPOptionsNOP:
		a.Kind, a.Payload, a.Description = gmsISPSet64, gmsISPCommand(3), "CMD03 original plain-mode options"
		copy(a.Payload[4:8], s.options[:])
	case gmsISPStart:
		a.Kind, a.Payload, a.Description = gmsISPSet64, gmsISPCommand(5), "CMD05 address0/block-count1024"
		binary.LittleEndian.PutUint32(a.Payload[4:8], 0)
		binary.LittleEndian.PutUint16(a.Payload[8:10], gmsISPBlockCount)
		// A submitted action may have reached the device even if its host API
		// later fails. Once issued, no guessed abort/retry/resume is allowed.
		s.started = true
	case gmsISPStartWait:
		a.Kind, a.WaitMS = gmsISPWait, 20
	case gmsISPStartRead:
		a.Kind, a.Description = gmsISPGet64, "CMD05 enable acknowledgement"
	case gmsISPFlashWait:
		a.Kind, a.WaitMS = gmsISPWait, 20
	case gmsISPStream:
		a.Kind, a.Block, a.Description = gmsISPSet64, s.block, "raw64 USER block"
		copy(a.Payload[:], s.image[s.block*64:(s.block+1)*64])
	case gmsISPStreamWait:
		// Original family14 timing profile5 pauses8ms after every block,
		// including the last block before the feedback GET.
		a.Kind, a.WaitMS, a.Description = gmsISPWait, 8, "original post-block delay"
	case gmsISPFeedback:
		a.Kind, a.Description = gmsISPGet64, "final CMD05 SUM16 feedback; not byte verification"
	case gmsISPReturn:
		if s.stop {
			s.receipt.StopDeferred, s.stage = true, gmsISPDone
			return gmsISPAction{}, fmt.Errorf("STOP after complete stream/SUM16; CMD07 not requested")
		}
		// Original 40EE40 submits an eight-byte command; zero padding is kept
		// inside a 64-byte Feature payload. This is separate from programming.
		a.Kind, a.Payload, a.Description = gmsISPSet64, gmsISPCommand(7), "CMD07 return USER"
	default:
		return gmsISPAction{}, s.fail(fmt.Errorf("invalid GMS host stage"))
	}
	s.pending = true
	return a, nil
}

func (s *gmsISPCandidatePlan) Accept(token uint32, reply []byte, actionError error) error {
	if s.stage == gmsISPFailed {
		return s.lastError
	}
	if !s.pending || token != s.token {
		return s.fail(fmt.Errorf("GMS stale/unissued action completion"))
	}
	if actionError != nil {
		return s.fail(fmt.Errorf("GMS stage %d: %w; no automatic retry", s.stage, actionError))
	}
	s.pending = false
	s.token++
	switch s.stage {
	case gmsISPProbeRead:
		var err error
		if s.options, err = gmsOriginalPlainOptions(reply); err != nil {
			return s.fail(err)
		}
		s.receipt.ROMFamilyConfirmed = true
	case gmsISPStartRead:
		if err := gmsValidateProgramAck(reply); err != nil {
			return s.fail(err)
		}
	case gmsISPStream:
		s.block++
		s.receipt.BytesAcceptedByHostAPI += 64
	case gmsISPStreamWait:
		if s.block < gmsISPBlockCount {
			s.stage = gmsISPStream
			return nil
		}
	case gmsISPFeedback:
		// Original enum14's final feedback consumes a 64-byte report and the
		// SUM16 at8..9. It does not establish a header/FA predicate here. Full
		// byte verification is not inferred from this checksum.
		if len(reply) != gmsISPPayloadBytes {
			return s.fail(fmt.Errorf("GMS final feedback must contain64 bytes"))
		}
		s.receipt.DeviceSUM16 = binary.LittleEndian.Uint16(reply[8:10])
		if s.receipt.DeviceSUM16 != s.receipt.ExpectedSUM16 {
			return s.fail(fmt.Errorf("GMS SUM16 mismatch: device %04X image %04X", s.receipt.DeviceSUM16, s.receipt.ExpectedSUM16))
		}
		s.receipt.SUM16Matched = true
	case gmsISPReturn:
		s.receipt.ReturnCommandAccepted = true
	}
	s.stage++
	return nil
}
