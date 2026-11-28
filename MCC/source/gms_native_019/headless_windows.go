//go:build windows

package main

import (
	"bufio"
	"crypto/sha256"
	"encoding/base64"
	"encoding/binary"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"hash/crc32"
	"os"
	"regexp"
	"strconv"
	"strings"
	"time"
	"unicode/utf16"
	"unsafe"
)

type nativeGMSRequest struct {
	RequestID  uint32 `json:"requestId"`
	Command    string `json:"command"`
	SourcePath string `json:"sourcePath"`
	Image      string `json:"image"`
	SHA256     string `json:"sha256"`
}
type nativeGMSReply struct {
	RequestID    uint32 `json:"requestId"`
	Stopped      bool   `json:"stopped"`
	Uncertain    bool   `json:"uncertain"`
	SourcePath   string `json:"sourcePath"`
	OK           bool   `json:"ok"`
	Error        string `json:"error"`
	Kind         string `json:"kind"`
	Path         string `json:"path"`
	Product      uint16 `json:"product"`
	Revision     uint16 `json:"revision"`
	UsagePage    uint16 `json:"usagePage"`
	Usage        uint16 `json:"usage"`
	FeatureBytes uint16 `json:"featureBytes"`
	InputBytes   uint16 `json:"inputBytes"`
	Location     string `json:"location"`
	Version      string `json:"version"`
}

func nativeGMSMetadata(h uintptr, x hidInfo) (nativeGMSReply, error) {
	r := nativeGMSReply{Path: x.Path, Location: x.Location}
	a, e := gmsHandleIdentity(h)
	if e != nil {
		return r, e
	}
	r.Product = a.PID
	r.Revision = a.Version
	r.UsagePage = a.UsagePage
	r.Usage = a.Usage
	r.FeatureBytes = a.FeatureLength
	var data uintptr
	ok, _, er := hid.NewProc("HidD_GetPreparsedData").Call(h, uintptr(unsafe.Pointer(&data)))
	if ok == 0 {
		return r, fmt.Errorf("GMS caps: %v", er)
	}
	defer hid.NewProc("HidD_FreePreparsedData").Call(data)
	var caps [32]uint16
	status, _, _ := hid.NewProc("HidP_GetCaps").Call(data, uintptr(unsafe.Pointer(&caps[0])))
	if uint32(status) != 0x00110000 {
		return r, fmt.Errorf("GMS caps unavailable")
	}
	r.InputBytes = caps[2]
	return r, nil
}

var nativeGMSVersionPattern = regexp.MustCompile(`^GMS (stable|beta) (0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:\.(0|[1-9][0-9]*))?$`)

func nativeGMSVersion(b []byte) (string, uint16, error) {
	if len(b) != 65536 {
		return "", 0, fmt.Errorf("GMS image must contain65536 bytes")
	}
	text := ""
	count := 0
	for at := 0; at <= len(b)-4; at++ {
		size := int(b[at])
		if b[at+1] != 3 || size < 4 || size&1 != 0 || at > len(b)-size {
			continue
		}
		words := make([]uint16, (size-2)/2)
		for i := range words {
			words[i] = binary.LittleEndian.Uint16(b[at+2+i*2:])
		}
		value := string(utf16.Decode(words))
		if strings.HasPrefix(value, "GMS stable ") || strings.HasPrefix(value, "GMS beta ") {
			text = value
			count++
		}
	}
	match := nativeGMSVersionPattern.FindStringSubmatch(text)
	if count != 1 || match == nil || match[1] == "beta" && match[4] == "" {
		return "", 0, fmt.Errorf("GMS canonical version descriptor missing")
	}
	major, e := strconv.Atoi(match[2])
	if e != nil || major > 9 {
		return "", 0, fmt.Errorf("GMS major outside BCD")
	}
	minor, e := strconv.Atoi(match[3])
	if e != nil || minor > 9 {
		return "", 0, fmt.Errorf("GMS minor outside BCD")
	}
	patch := 0
	if match[4] != "" {
		patch, e = strconv.Atoi(match[4])
		if e != nil || patch > 99 {
			return "", 0, fmt.Errorf("GMS patch outside BCD")
		}
	}
	revision := uint16((major << 12) | (minor << 8) | ((patch / 10) << 4) | (patch % 10))
	found := 0
	for at := 0; at <= len(b)-18; at++ {
		p := b[at:]
		if p[0] == 18 && p[1] == 1 && p[8] == 0x45 && p[9] == 12 && p[10] == 6 && p[11] == 0x80 {
			found++
			if p[7] != 64 || binary.LittleEndian.Uint16(p[12:]) != revision {
				return "", 0, fmt.Errorf("GMS USB version mismatch")
			}
		}
	}
	if found != 1 {
		return "", 0, fmt.Errorf("GMS USB identity is ambiguous")
	}
	return text, revision, nil
}
func nativeGMSImage(b []byte) error {
	if _, _, e := nativeGMSVersion(b); e != nil {
		return e
	}
	sp, reset := binary.LittleEndian.Uint32(b), binary.LittleEndian.Uint32(b[4:])
	if sp <= 0x20000000 || sp > 0x20002000 || sp&7 != 0 || reset < 193 || reset >= 65536 || reset&1 == 0 {
		return fmt.Errorf("GMS vector mismatch")
	}
	if binary.LittleEndian.Uint32(b[65532:]) != 0xaaaa5555 {
		return fmt.Errorf("GMS image marker mismatch")
	}
	p := b[0xee00:0xee40]
	fields := []uint32{0x4e554d31, 3, 0xe000, 0xed80, 0xff40, 0xffc0, 512, 576, 3, 4, 64, 3}
	if string(p[:8]) != "MNUMRGB4" {
		return fmt.Errorf("GMS layout marker missing")
	}
	for i, v := range fields {
		if binary.LittleEndian.Uint32(p[8+i*4:]) != v {
			return fmt.Errorf("GMS layout mismatch")
		}
	}
	if binary.LittleEndian.Uint32(p[56:]) != crc32.ChecksumIEEE(p[:56]) || binary.LittleEndian.Uint32(p[60:]) != 0x344b4f4d {
		return fmt.Errorf("GMS layout checksum mismatch")
	}
	return nil
}
func nativeGMSProgram(binding *gmsSessionBinding, image []byte, clean bool) (gmsISPReceipt, error) {
	if binding == nil || binding.Handle == 0 {
		return gmsISPReceipt{}, fmt.Errorf("GMS BOOT session not held")
	}
	if err := gmsValidateROMVersion(binding.ROMPreflight); err != nil {
		return gmsISPReceipt{}, err
	}
	plan, err := newGMSPlanFromFreshPreflight(image, binding.ROMPreflight)
	binding.ROMPreflight = nil
	if err != nil {
		return gmsISPReceipt{}, err
	}
	for !plan.Done() {
		if clean && plan.stage == gmsISPReturn {
			plan.RequestStop()
		}
		a, e := gmsNextBoundAction(plan)
		if e != nil {
			r := plan.Receipt()
			if clean && plan.Done() && r.SUM16Matched {
				return r, nil
			}
			return r, e
		}
		var reply []byte
		var failure error
		switch a.Kind {
		case gmsISPSet64:
			failure = setFeature(binding.Handle, a.Payload[:])
		case gmsISPGet64:
			reply, failure = getFeature(binding.Handle)
		case gmsISPWait:
			time.Sleep(time.Duration(a.WaitMS) * time.Millisecond)
		default:
			failure = fmt.Errorf("invalid GMS action")
		}
		if e = plan.Accept(a.Token, reply, failure); e != nil {
			return plan.Receipt(), e
		}
	}
	return plan.Receipt(), nil
}
func nativeGMSReturned(location, version string, revision uint16) (nativeGMSReply, error) {
	deadline := time.Now().Add(12 * time.Second)
	for time.Now().Before(deadline) {
		var found nativeGMSReply
		count := 0
		for _, x := range enumerateHID() {
			if !eligibleGMSUser(x) || x.Location != location {
				continue
			}
			h, e := openGMSUser(x.Path)
			if e != nil {
				continue
			}
			m, e := gmsUSBMarkersOnHandle(h)
			if e == nil && m.Index4Read && m.Index4 == version {
				r, e := nativeGMSMetadata(h, x)
				if e == nil && r.Revision == revision {
					found = r
					count++
				}
			}
			pCloseHandle.Call(h)
		}
		if count == 1 {
			return found, nil
		}
		if count > 1 {
			return nativeGMSReply{}, fmt.Errorf("multiple GMS USER collections after return")
		}
		time.Sleep(120 * time.Millisecond)
	}
	return nativeGMSReply{}, fmt.Errorf("GMS USER return not confirmed")
}
func nativeGMSEmit(encoder *json.Encoder, q nativeGMSRequest, r nativeGMSReply) {
	r.RequestID = q.RequestID
	r.Kind = q.Command
	encoder.Encode(r)
}

var nativeExpectedUserPath string
var nativeActiveRequest uint32

func nativeGMSHandle(q nativeGMSRequest) (nativeGMSReply, bool) {
	r := nativeGMSReply{}
	if q.Command == "close" {
		gmsClearBinding()
		r.OK = true
		return r, true
	}
	if q.Command == "boot" {
		nativeExpectedUserPath = q.SourcePath
		b, e := gmsReadyBinding()
		if e == nil {
			r, e = nativeGMSMetadata(b.Handle, b.ROM)
			r.SourcePath = b.Source.Info.Path
		}
		if e != nil {
			r.Error = e.Error()
		} else {
			r.OK = true
		}
		return r, false
	}
	if q.Command == "resume" {
		b, e := gmsResumeROM(q.SourcePath)
		if e == nil {
			r, e = nativeGMSMetadata(b.Handle, b.ROM)
			r.SourcePath = b.Source.Info.Path
		}
		if e != nil {
			r.Error = e.Error()
		} else {
			r.OK = true
		}
		return r, false
	}
	if q.Command != "program" && q.Command != "clean" {
		r.Error = "Unknown GMS command"
		return r, false
	}
	b := gmsBindingSnapshot()
	if b == nil || b.Handle == 0 {
		r.Error = "GMS source BOOT binding is unavailable"
		return r, false
	}
	b, e := gmsReadyBinding()
	if e != nil {
		r.Error = e.Error()
		return r, false
	}
	var image []byte
	if q.Command == "clean" {
		image = make([]byte, 65536)
	} else {
		image, e = base64.StdEncoding.DecodeString(q.Image)
		if e == nil {
			sum := sha256.Sum256(image)
			if !strings.EqualFold(hex.EncodeToString(sum[:]), q.SHA256) {
				e = fmt.Errorf("GMS image checksum mismatch")
			}
		}
		if e == nil {
			e = nativeGMSImage(image)
		}
		if e != nil {
			r.Error = e.Error()
			return r, false
		}
	}
	receipt, e := nativeGMSProgram(b, image, q.Command == "clean")
	stopped := receipt.StopDeferred && receipt.SUM16Matched
	if stopped {
		e = nil
	}
	if e == nil && !receipt.SUM16Matched {
		e = fmt.Errorf("GMS SUM16 not confirmed")
	}
	if e == nil && q.Command == "program" && !stopped {
		location := b.Source.Info.Location
		gmsClearBinding()
		version, revision, failure := nativeGMSVersion(image)
		if failure != nil {
			return r, true
		}
		r, e = nativeGMSReturned(location, version, revision)
	} else if e == nil {
		r, e = nativeGMSMetadata(b.Handle, b.ROM)
	}
	r.Stopped = stopped && q.Command == "program"
	r.Uncertain = receipt.ProgramOutcomeUnknown
	if e != nil {
		r.Error = e.Error()
	} else {
		r.OK = true
	}
	return r, e != nil
}
func nativeBoot019Main() {
	if len(os.Args) != 1 {
		fmt.Fprintln(os.Stderr, "GMS session takes no arguments")
		os.Exit(1)
	}
	uiMu.Lock()
	activeImageTarget = targetGMS
	stopRequested = false
	uiMu.Unlock()
	defer gmsClearBinding()
	encoder := json.NewEncoder(os.Stdout)
	requests := make(chan nativeGMSRequest)
	go func() {
		defer close(requests)
		scanner := bufio.NewScanner(os.Stdin)
		scanner.Buffer(make([]byte, 4096), 200000)
		for scanner.Scan() {
			var q nativeGMSRequest
			if json.Unmarshal(scanner.Bytes(), &q) != nil || q.RequestID == 0 {
				return
			}
			uiMu.Lock()
			if q.Command == "stop" {
				if q.RequestID == nativeActiveRequest {
					stopRequested = true
				}
				uiMu.Unlock()
				continue
			}
			if nativeActiveRequest != 0 {
				uiMu.Unlock()
				return
			}
			nativeActiveRequest = q.RequestID
			stopRequested = false
			uiMu.Unlock()
			requests <- q
		}
	}()
	for q := range requests {
		r, terminal := nativeGMSHandle(q)
		uiMu.Lock()
		nativeActiveRequest = 0
		uiMu.Unlock()
		nativeGMSEmit(encoder, q, r)
		if terminal || q.Command == "close" {
			return
		}
	}
}
