//go:build windows

package main

import (
	"encoding/hex"
	"fmt"
	"strings"
	"sync"
	"syscall"
	"unsafe"
)

// Keep the supplied SONiX factory profile (record13 = 20 02) distinct from
// the actual MEDVED NUM ROM response. The user's 0.13 log contains
// 01 AA 55 00 FA FA FA FA 20 03 00 00 00 00 00 00 on 0C45:7040,
// collection 000C:0001/65. The user confirmed SONiX Program PASS with
// SN32F24xB selected. This observed tuple is not a global alias for20 03:
// the factory table assigns20 03 to SN8F2267F/7050, which remains excluded.
// A payload ACK alone never authorizes writes: openAndProbe additionally
// checks validNUMISPIdentity with the actual enumerated collection.
func validNUMVersion(p []byte) bool {
	if len(p) != 64 || p[0] != 1 || p[1] != 0xaa || p[2] != 0x55 || p[3] != 0 ||
		p[8] != 0x20 || p[10] != 0 || p[11] != 0 {
		return false
	}
	if p[9] == 2 {
		return true
	}
	return p[9] == 3 && p[4] == 0xfa && p[5] == 0xfa && p[6] == 0xfa && p[7] == 0xfa
}
func validNUMISPIdentity(x hidInfo, p []byte) bool {
	if !eligibleNUMISP(x) || !validNUMVersion(p) {
		return false
	}
	if p[9] == 2 {
		return true
	}
	return x.PID == bootPID && x.UsagePage == 0x000c && x.Usage == 1 && x.FeatureLength == wireSize &&
		p[12] == 0 && p[13] == 0 && p[14] == 0 && p[15] == 0
}
func numISPIdentityName(p []byte) string {
	if validNUMVersion(p) && p[9] == 3 {
		return "MEDVED NUM observed ROM 20 03 / CS0"
	}
	return "SONiX factory SN32F248B 20 02"
}
func eligibleNUMISP(x hidInfo) bool {
	return x.VID == targetVID && x.FeatureLength >= wireSize &&
		(x.PID == bootPID || (x.PID == userPID && x.UsagePage >= 0xff00))
}

type romOpenAttempt struct{ access, share uintptr }

func sonixROMOpenPlan() [2]romOpenAttempt {
	// SONiX 2.3.3.8 at VA42244B..422488 and 4225DE..422623:
	// CreateFile(RW, SHARE_READ|SHARE_WRITE), then access0 with the same share.
	return [2]romOpenAttempt{{GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE},
		{0, FILE_SHARE_READ | FILE_SHARE_WRITE}}
}
func openISPFeature(x hidInfo) (uintptr, error) {
	if !eligibleNUMISP(x) {
		return 0, fmt.Errorf("not an eligible NUM ISP collection")
	}
	if x.PID != bootPID {
		return openRW(x.Path)
	}
	var failures []string
	for _, attempt := range sonixROMOpenPlan() {
		h, err := openPathShare(x.Path, attempt.access, attempt.share)
		if err == nil {
			probeMu.Lock()
			first := !openedISPPaths[x.Path]
			openedISPPaths[x.Path] = true
			probeMu.Unlock()
			if first {
				appendLog(fmt.Sprintf("[ISP OPEN] 0C45:7040 usage=%04X:%04X feature=%d access=0x%08X share=%d; awaiting CMD01 identity\r\n", x.UsagePage, x.Usage, x.FeatureLength, attempt.access, attempt.share))
			}
			return h, nil
		}
		failures = append(failures, fmt.Sprintf("access=0x%08X share=%d: %v", attempt.access, attempt.share, err))
	}
	return 0, fmt.Errorf("SONiX Feature open failed: %s", strings.Join(failures, "; "))
}

func ispMode(path string) string {
	if strings.Contains(strings.ToLower(path), "pid_7040") {
		return "ROM BOOT 0C45:7040"
	}
	return "IN-PLACE ISP 0C45:8007"
}

func readHIDCaps(path string) (usagePage, usage, featureLength uint16) {
	h, err := openPath(path, 0)
	if err != nil {
		return
	}
	defer pCloseHandle.Call(h)
	var data uintptr
	ok, _, _ := hid.NewProc("HidD_GetPreparsedData").Call(h, uintptr(unsafe.Pointer(&data)))
	if ok == 0 {
		return
	}
	defer hid.NewProc("HidD_FreePreparsedData").Call(data)
	// HIDP_CAPS is 64 bytes; these first five USHORTs are the documented fields.
	var caps [32]uint16
	status, _, _ := hid.NewProc("HidP_GetCaps").Call(data, uintptr(unsafe.Pointer(&caps[0])))
	if uint32(status) != 0x00110000 {
		return
	}
	return caps[1], caps[0], caps[4]
}

var probeMu sync.Mutex
var failedProbePaths = map[string]bool{}
var openedISPPaths = map[string]bool{}

func resetNUMProbeLog() {
	probeMu.Lock()
	defer probeMu.Unlock()
	failedProbePaths = map[string]bool{}
	openedISPPaths = map[string]bool{}
}

func noteProbeFailure(x hidInfo, err error) {
	probeMu.Lock()
	first := !failedProbePaths[x.Path]
	failedProbePaths[x.Path] = true
	probeMu.Unlock()
	if first {
		appendLog(fmt.Sprintf("[ISP PROBE] VID:PID=%04X:%04X usage=%04X:%04X feature=%d path=%s: %v\r\n", x.VID, x.PID, x.UsagePage, x.Usage, x.FeatureLength, x.Path, err))
	}
}
func logNUMTopology() {
	for _, x := range enumerateHID() {
		if x.VID == targetVID && (x.PID == bootPID || x.PID == userPID) {
			appendLog(fmt.Sprintf("[HID] %04X:%04X usage=%04X:%04X feature=%d path=%s\r\n", x.VID, x.PID, x.UsagePage, x.Usage, x.FeatureLength, x.Path))
		}
	}
}
func selectedISPPassword() ([4]byte, error) {
	var result [4]byte
	var text [64]uint16
	pGetWindowTextW.Call(hISPPassword, uintptr(unsafe.Pointer(&text[0])), uintptr(len(text)))
	raw := strings.ReplaceAll(strings.TrimSpace(syscall.UTF16ToString(text[:])), " ", "")
	b, err := hex.DecodeString(raw)
	if err != nil || len(b) != 4 {
		return result, fmt.Errorf("ISP password: enter exactly four hexadecimal bytes (8 digits)")
	}
	copy(result[:], b)
	return result, nil
}
