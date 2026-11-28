//go:build windows

package main

import (
	"crypto/sha256"
	"encoding/binary"
	"fmt"
	"os"
	"path/filepath"
	"sort"
	"strings"
	"sync"
	"syscall"
	"time"
	"unicode/utf16"
	"unsafe"
)

const (
	targetVID = 0x0C45
	userPID   = 0x8007
	bootPID   = 0x7040

	qmkVID = 0x3434
	qmkPID = 0xFE0E // Keychron K8 QMK ANSI image used for recovery test

	reportSize = 64
	wireSize   = 65

	WM_DESTROY        = 0x0002
	WM_CLOSE          = 0x0010
	WM_PAINT          = 0x000F
	WM_COMMAND        = 0x0111
	WM_DRAWITEM       = 0x002B
	WM_CTLCOLORSTATIC = 0x0138
	WM_CTLCOLOREDIT   = 0x0133
	WM_SETFONT        = 0x0030
	WM_APP_UI         = 0x8001

	WS_OVERLAPPED   = 0x00000000
	WS_CAPTION      = 0x00C00000
	WS_SYSMENU      = 0x00080000
	WS_MINIMIZEBOX  = 0x00020000
	WS_CLIPCHILDREN = 0x02000000
	WS_VISIBLE      = 0x10000000
	WS_CHILD        = 0x40000000
	WS_BORDER       = 0x00800000
	WS_VSCROLL      = 0x00200000

	ES_MULTILINE   = 0x0004
	ES_AUTOVSCROLL = 0x0040
	ES_READONLY    = 0x0800

	BS_OWNERDRAW = 0x0000000B
	SS_OWNERDRAW = 0x0000000D

	SW_SHOW       = 5
	CW_USEDEFAULT = 0x80000000

	DIGCF_PRESENT         = 0x2
	DIGCF_DEVICEINTERFACE = 0x10
	FILE_SHARE_READ       = 1
	FILE_SHARE_WRITE      = 2
	OPEN_EXISTING         = 3
	GENERIC_READ          = 0x80000000
	GENERIC_WRITE         = 0x40000000
	INVALID_HANDLE_VALUE  = ^uintptr(0)

	MB_OK              = 0x00000000
	MB_OKCANCEL        = 0x00000001
	MB_ICONERROR       = 0x00000010
	MB_ICONWARNING     = 0x00000030
	MB_ICONINFORMATION = 0x00000040
	IDOK               = 1

	OFN_FILEMUSTEXIST = 0x00001000
	OFN_PATHMUSTEXIST = 0x00000800
	OFN_HIDEREADONLY  = 0x00000004

	DT_CENTER     = 0x00000001
	DT_VCENTER    = 0x00000004
	DT_SINGLELINE = 0x00000020
	TRANSPARENT   = 1

	ODS_SELECTED = 0x0001
	ODS_DISABLED = 0x0004

	cmdGetFWVersion       = 0x01
	cmdCompareISPPassword = 0x02
	cmdSetEncryption      = 0x03
	cmdEnableProgram      = 0x05
	cmdGetChecksum        = 0x06
	cmdReturnUser         = 0x07

	idDetect    = 100
	idBrowse    = 101
	idFlash     = 102
	idStop      = 103
	idBoot      = 104
	idClean     = 105
	idRead      = 106
	idVerify    = 107
	idSaveLog   = 108
	idClearLog  = 109
	idTargetGAM = 110
	idTargetGMS = 111
	idProgress  = 400
)

var (
	user32   = syscall.NewLazyDLL("user32.dll")
	kernel32 = syscall.NewLazyDLL("kernel32.dll")
	setupapi = syscall.NewLazyDLL("setupapi.dll")
	hid      = syscall.NewLazyDLL("hid.dll")
	gdi32    = syscall.NewLazyDLL("gdi32.dll")
	comdlg32 = syscall.NewLazyDLL("comdlg32.dll")

	pDefWindowProcW                   = user32.NewProc("DefWindowProcW")
	pRegisterClassW                   = user32.NewProc("RegisterClassW")
	pCreateWindowExW                  = user32.NewProc("CreateWindowExW")
	pShowWindow                       = user32.NewProc("ShowWindow")
	pUpdateWindow                     = user32.NewProc("UpdateWindow")
	pGetMessageW                      = user32.NewProc("GetMessageW")
	pTranslateMessage                 = user32.NewProc("TranslateMessage")
	pDispatchMessageW                 = user32.NewProc("DispatchMessageW")
	pPostQuitMessage                  = user32.NewProc("PostQuitMessage")
	pSetWindowTextW                   = user32.NewProc("SetWindowTextW")
	pSendMessageW                     = user32.NewProc("SendMessageW")
	pGetWindowTextW                   = user32.NewProc("GetWindowTextW")
	pEnableWindow                     = user32.NewProc("EnableWindow")
	pMessageBoxW                      = user32.NewProc("MessageBoxW")
	pInvalidateRect                   = user32.NewProc("InvalidateRect")
	pPostMessageW                     = user32.NewProc("PostMessageW")
	pFillRect                         = user32.NewProc("FillRect")
	pFrameRect                        = user32.NewProc("FrameRect")
	pDrawTextW                        = user32.NewProc("DrawTextW")
	pSetBkMode                        = gdi32.NewProc("SetBkMode")
	pSetTextColor                     = gdi32.NewProc("SetTextColor")
	pSetBkColor                       = gdi32.NewProc("SetBkColor")
	pCreateSolidBrush                 = gdi32.NewProc("CreateSolidBrush")
	pDeleteObject                     = gdi32.NewProc("DeleteObject")
	pCreateFontW                      = gdi32.NewProc("CreateFontW")
	pGetModuleHandleW                 = kernel32.NewProc("GetModuleHandleW")
	pCreateFileW                      = kernel32.NewProc("CreateFileW")
	pCloseHandle                      = kernel32.NewProc("CloseHandle")
	pHidDGetHidGuid                   = hid.NewProc("HidD_GetHidGuid")
	pHidDGetAttributes                = hid.NewProc("HidD_GetAttributes")
	pHidDGetProductString             = hid.NewProc("HidD_GetProductString")
	pHidDSetFeature                   = hid.NewProc("HidD_SetFeature")
	pHidDGetFeature                   = hid.NewProc("HidD_GetFeature")
	pSetupDiGetClassDevsW             = setupapi.NewProc("SetupDiGetClassDevsW")
	pSetupDiEnumDeviceInterfaces      = setupapi.NewProc("SetupDiEnumDeviceInterfaces")
	pSetupDiGetDeviceInterfaceDetailW = setupapi.NewProc("SetupDiGetDeviceInterfaceDetailW")
	pSetupDiDestroyDeviceInfoList     = setupapi.NewProc("SetupDiDestroyDeviceInfoList")
	pGetOpenFileNameW                 = comdlg32.NewProc("GetOpenFileNameW")

	hwndMain                                                          uintptr
	hDevice, hFirmware, hFwInfo, hStatus, hLog, hProgress             uintptr
	hBtnDetect, hBtnBoot, hBtnBrowse, hBtnFlash, hBtnClean, hBtnStop  uintptr
	hBtnRead, hBtnVerify                                              uintptr
	hBtnSaveLog, hBtnClearLog, hISPPassword, hProfile                 uintptr
	hBtnTargetGAM, hBtnTargetGMS                                      uintptr
	hFont, hTitleFont                                                 uintptr
	brBlack, brPanel, brButton, brButtonPressed, brBorder, brProgress uintptr

	uiMu                sync.Mutex
	logText             string
	selectedFirmware    string
	selectedBytes       []byte
	selectedChecksum    uint16
	selectedSHA         string
	activeImageTarget   imageTarget = targetGAM
	selectedImageTarget imageTarget
	progressValue       int
	busy                bool
	stopRequested       bool
	programStarted      bool
	pageStates          [64]byte
	uiQueue             = make(chan func(), 512)
)

type GUID struct {
	D1     uint32
	D2, D3 uint16
	D4     [8]byte
}
type WNDCLASS struct {
	Style                              uint32
	WndProc                            uintptr
	ClsExtra, WndExtra                 int32
	Instance, Icon, Cursor, Background uintptr
	MenuName, ClassName                *uint16
}
type MSG struct {
	Hwnd           uintptr
	Message        uint32
	WParam, LParam uintptr
	Time           uint32
	Pt             struct{ X, Y int32 }
}
type RECT struct{ Left, Top, Right, Bottom int32 }
type DRAWITEMSTRUCT struct {
	CtlType, CtlID, ItemID, ItemAction, ItemState uint32
	HwndItem, HDC                                 uintptr
	RcItem                                        RECT
	ItemData                                      uintptr
}
type SPDeviceInterfaceData struct {
	CbSize             uint32
	InterfaceClassGuid GUID
	Flags              uint32
	Reserved           uintptr
}
type HIDDAttributes struct {
	Size                               uint32
	VendorID, ProductID, VersionNumber uint16
}
type hidInfo struct {
	Path                                      string
	VID, PID, Version                         uint16
	UsagePage, Usage, FeatureLength           uint16
	Location, PhysicalInstance, LocationError string
}
type OPENFILENAMEW struct {
	LStructSize       uint32
	HwndOwner         uintptr
	HInstance         uintptr
	LpstrFilter       *uint16
	LpstrCustomFilter *uint16
	NMaxCustFilter    uint32
	NFilterIndex      uint32
	LpstrFile         *uint16
	NMaxFile          uint32
	LpstrFileTitle    *uint16
	NMaxFileTitle     uint32
	LpstrInitialDir   *uint16
	LpstrTitle        *uint16
	Flags             uint32
	NFileOffset       uint16
	NFileExtension    uint16
	LpstrDefExt       *uint16
	LCustData         uintptr
	LpfnHook          uintptr
	LpTemplateName    *uint16
	PvReserved        uintptr
	DwReserved        uint32
	FlagsEx           uint32
}

func color(r, g, b byte) uintptr { return uintptr(uint32(r) | uint32(g)<<8 | uint32(b)<<16) }
func w(s string) *uint16         { p, _ := syscall.UTF16PtrFromString(s); return p }
func min(a, b int) int {
	if a < b {
		return a
	}
	return b
}
func signed32(v int32) uintptr { return uintptr(uint64(int64(v))) }

func uiPost(fn func()) {
	if fn == nil {
		return
	}
	// Headless adapter: zero handles execute only no-op presentation closures.
	if hwndMain == 0 {
		fn()
		return
	}
	select {
	case uiQueue <- fn:
	default:
		go func() { uiQueue <- fn; pPostMessageW.Call(hwndMain, WM_APP_UI, 0, 0) }()
		return
	}
	if hwndMain != 0 {
		pPostMessageW.Call(hwndMain, WM_APP_UI, 0, 0)
	}
}
func setNow(h uintptr, s string) {
	if h != 0 {
		pSetWindowTextW.Call(h, uintptr(unsafe.Pointer(w(s))))
	}
}
func enableNow(h uintptr, on bool) {
	if h == 0 {
		return
	}
	if on {
		pEnableWindow.Call(h, 1)
	} else {
		pEnableWindow.Call(h, 0)
	}
}
func set(h uintptr, s string)   { uiPost(func() { setNow(h, s) }) }
func enable(h uintptr, on bool) { uiPost(func() { enableNow(h, on) }) }
func messageLater(title, text string, flags uintptr) {
	uiPost(func() { message(title, text, flags) })
}
func appendLog(s string) {
	uiMu.Lock()
	logText += s
	snap := logText
	uiMu.Unlock()
	set(hLog, snap)
}
func setStatus(s string) { set(hStatus, s) }
func setProgress(v int) {
	if v < 0 {
		v = 0
	}
	if v > 100 {
		v = 100
	}
	uiMu.Lock()
	progressValue = v
	uiMu.Unlock()
	if hProgress != 0 {
		uiPost(func() { pInvalidateRect.Call(hProgress, 0, 1) })
	}
}
func setBusy(v bool) {
	uiMu.Lock()
	busy = v
	uiMu.Unlock()
	enable(hBtnDetect, !v)
	target := currentImageTarget()
	canDevice := target == targetGAM || target == targetGMS
	enable(hBtnBoot, !v && canDevice)
	enable(hBtnBrowse, !v)
	enable(hBtnFlash, !v && canDevice && selectedFirmware != "")
	enable(hBtnClean, !v && target == targetGAM)
	enable(hBtnRead, !v && canDevice)
	enable(hBtnVerify, !v && canDevice && selectedFirmware != "")
	enable(hBtnTargetGAM, !v)
	enable(hBtnTargetGMS, !v)
	enable(hBtnStop, v)
	enable(hISPPassword, !v && target == targetGAM)
}

func label(parent uintptr, text string, x, y, wid, hei int32, title bool) uintptr {
	h, _, _ := pCreateWindowExW.Call(0, uintptr(unsafe.Pointer(w("STATIC"))), uintptr(unsafe.Pointer(w(text))), WS_CHILD|WS_VISIBLE, uintptr(x), uintptr(y), uintptr(wid), uintptr(hei), parent, 0, 0, 0)
	if h != 0 {
		f := hFont
		if title {
			f = hTitleFont
		}
		pSendMessageW.Call(h, WM_SETFONT, f, 1)
	}
	return h
}
func button(parent uintptr, text string, id int, x, y, wid, hei int32) uintptr {
	h, _, _ := pCreateWindowExW.Call(0, uintptr(unsafe.Pointer(w("BUTTON"))), uintptr(unsafe.Pointer(w(text))), WS_CHILD|WS_VISIBLE|BS_OWNERDRAW, uintptr(x), uintptr(y), uintptr(wid), uintptr(hei), parent, uintptr(id), 0, 0)
	if h != 0 {
		pSendMessageW.Call(h, WM_SETFONT, hFont, 1)
	}
	return h
}
func panelStatic(parent uintptr, text string, x, y, wid, hei int32) uintptr {
	h, _, _ := pCreateWindowExW.Call(0, uintptr(unsafe.Pointer(w("STATIC"))), uintptr(unsafe.Pointer(w(text))), WS_CHILD|WS_VISIBLE|WS_BORDER, uintptr(x), uintptr(y), uintptr(wid), uintptr(hei), parent, 0, 0, 0)
	if h != 0 {
		pSendMessageW.Call(h, WM_SETFONT, hFont, 1)
	}
	return h
}

func utf16ZFromBytes(b []byte) string {
	u := make([]uint16, 0, len(b)/2)
	for i := 0; i+1 < len(b); i += 2 {
		v := binary.LittleEndian.Uint16(b[i : i+2])
		if v == 0 {
			break
		}
		u = append(u, v)
	}
	return syscall.UTF16ToString(u)
}
func enumerateHID() []hidInfo {
	var g GUID
	pHidDGetHidGuid.Call(uintptr(unsafe.Pointer(&g)))
	ds, _, _ := pSetupDiGetClassDevsW.Call(uintptr(unsafe.Pointer(&g)), 0, 0, DIGCF_PRESENT|DIGCF_DEVICEINTERFACE)
	if ds == INVALID_HANDLE_VALUE {
		return nil
	}
	defer pSetupDiDestroyDeviceInfoList.Call(ds)
	var out []hidInfo
	for i := uint32(0); ; i++ {
		var d SPDeviceInterfaceData
		d.CbSize = uint32(unsafe.Sizeof(d))
		r, _, _ := pSetupDiEnumDeviceInterfaces.Call(ds, 0, uintptr(unsafe.Pointer(&g)), uintptr(i), uintptr(unsafe.Pointer(&d)))
		if r == 0 {
			break
		}
		var need uint32
		pSetupDiGetDeviceInterfaceDetailW.Call(ds, uintptr(unsafe.Pointer(&d)), 0, 0, uintptr(unsafe.Pointer(&need)), 0)
		if need < 8 || need > 65536 {
			continue
		}
		buf := make([]byte, need)
		*(*uint32)(unsafe.Pointer(&buf[0])) = 8
		var devInfo gmsSPDevInfoData
		devInfo.CbSize = uint32(unsafe.Sizeof(devInfo))
		r, _, _ = pSetupDiGetDeviceInterfaceDetailW.Call(ds, uintptr(unsafe.Pointer(&d)), uintptr(unsafe.Pointer(&buf[0])), uintptr(need), uintptr(unsafe.Pointer(&need)), uintptr(unsafe.Pointer(&devInfo)))
		if r == 0 {
			continue
		}
		path := utf16ZFromBytes(buf[4:])
		if path == "" {
			continue
		}
		// CLI inventory scope only: do not open other vendors/QMK devices.
		if !strings.Contains(strings.ToLower(path), "vid_0c45") {
			continue
		}
		h, err := openPath(path, 0)
		if err != nil {
			continue
		}
		var a HIDDAttributes
		a.Size = uint32(unsafe.Sizeof(a))
		ok, _, _ := pHidDGetAttributes.Call(h, uintptr(unsafe.Pointer(&a)))
		pCloseHandle.Call(h)
		if ok != 0 {
			up, usage, featureLen := readHIDCaps(path)
			x := hidInfo{Path: path, VID: a.VendorID, PID: a.ProductID, Version: a.VersionNumber, UsagePage: up, Usage: usage, FeatureLength: featureLen}
			if x.VID == 0x0c45 && (x.PID == 0x8006 || x.PID == 0x8007 || x.PID == 0x7040) {
				location, instance, err := gmsHIDPhysicalLocation(ds, &devInfo, x.VID, x.PID)
				x.Location, x.PhysicalInstance = location, instance
				if err != nil {
					x.LocationError = err.Error()
				}
			}
			out = append(out, x)
		}
	}
	sort.Slice(out, func(i, j int) bool { return strings.ToLower(out[i].Path) < strings.ToLower(out[j].Path) })
	return out
}
func pathsForVIDPID(vid, pid uint16) []hidInfo {
	var o []hidInfo
	for _, x := range enumerateHID() {
		if x.VID == vid && x.PID == pid {
			o = append(o, x)
		}
	}
	return o
}
func pathsFor(pid uint16) []hidInfo { return pathsForVIDPID(targetVID, pid) }
func qmkPaths() []hidInfo           { return pathsForVIDPID(qmkVID, qmkPID) }
func openPath(path string, access uintptr) (uintptr, error) {
	return openPathShare(path, access, FILE_SHARE_READ|FILE_SHARE_WRITE)
}
func openPathShare(path string, access, share uintptr) (uintptr, error) {
	p, _ := syscall.UTF16PtrFromString(path)
	h, _, e := pCreateFileW.Call(uintptr(unsafe.Pointer(p)), access, share, 0, OPEN_EXISTING, 0, 0)
	if h == INVALID_HANDLE_VALUE {
		return 0, fmt.Errorf("CreateFile: %v", e)
	}
	return h, nil
}
func openRW(path string) (uintptr, error) {
	for _, a := range []uintptr{GENERIC_READ | GENERIC_WRITE, GENERIC_WRITE, GENERIC_READ} {
		if h, e := openPathShare(path, a, 0); e == nil {
			return h, nil
		}
	}
	return 0, fmt.Errorf("cannot open HID interface for feature reports")
}

func hidProductString(path string) string {
	h, e := openPath(path, 0)
	if e != nil {
		return ""
	}
	defer pCloseHandle.Call(h)
	buf := make([]uint16, 256)
	r, _, _ := pHidDGetProductString.Call(h, uintptr(unsafe.Pointer(&buf[0])), uintptr(len(buf)*2))
	if r == 0 {
		return ""
	}
	return strings.TrimSpace(syscall.UTF16ToString(buf))
}

// medvedFF13BootPaths identifies ONLY the new MEDVED firmware's dedicated
// FF13/0001 Feature transport by a read-only GET_FEATURE signature.
// No boot command is sent by this probe.
func medvedFF13BootPaths() []hidInfo {
	var out []hidInfo
	for _, x := range pathsFor(userPID) {
		h, e := openRW(x.Path)
		if e != nil {
			continue
		}
		r, ge := getFeature(h)
		pCloseHandle.Call(h)
		if ge == nil && len(r) >= 8 && string(r[:8]) == "MVDN6KOK" {
			out = append(out, x)
		}
	}
	return out
}

// medvedLegacySWBootPaths preserves the ALPHA 0.9 route for the older
// MEDVED SAFE+SWBOOT 007 firmware. Product-string gating prevents this
// Report-ID-1 command from ever being sent to stock Dark Project firmware.
func medvedLegacySWBootPaths() []hidInfo {
	const product = "MEDVED NUMPAD SAFE+SWBOOT 007"
	var out []hidInfo
	for _, x := range pathsFor(userPID) {
		if hidProductString(x.Path) == product {
			out = append(out, x)
		}
	}
	return out
}
func setFeature(h uintptr, payload []byte) error {
	if len(payload) != reportSize {
		return fmt.Errorf("internal payload=%d", len(payload))
	}
	b := make([]byte, wireSize)
	copy(b[1:], payload)
	r, _, e := pHidDSetFeature.Call(h, uintptr(unsafe.Pointer(&b[0])), uintptr(len(b)))
	if r == 0 {
		return fmt.Errorf("HidD_SetFeature: %v", e)
	}
	return nil
}

func setFeatureReport(h uintptr, reportID byte, payload []byte) error {
	if len(payload) != reportSize {
		return fmt.Errorf("internal payload=%d", len(payload))
	}
	b := make([]byte, wireSize)
	b[0] = reportID
	copy(b[1:], payload)
	r, _, e := pHidDSetFeature.Call(h, uintptr(unsafe.Pointer(&b[0])), uintptr(len(b)))
	if r == 0 {
		return fmt.Errorf("HidD_SetFeature(report %d): %v", reportID, e)
	}
	return nil
}
func getFeature(h uintptr) ([]byte, error) {
	b := make([]byte, wireSize)
	r, _, e := pHidDGetFeature.Call(h, uintptr(unsafe.Pointer(&b[0])), uintptr(len(b)))
	if r == 0 {
		return nil, fmt.Errorf("HidD_GetFeature: %v", e)
	}
	return b[1:], nil
}
func commandPayload(op byte) []byte {
	p := make([]byte, reportSize)
	p[0] = op
	p[1] = 0xAA
	p[2] = 0x55
	return p
}
func isAck(p []byte, op byte) bool {
	if len(p) != reportSize || p[0] != op || p[1] != 0xAA || p[2] != 0x55 || p[3] != 0 {
		return false
	}
	if op == cmdGetFWVersion {
		return validNUMVersion(p)
	}
	return p[4] == 0xFA && p[5] == 0xFA && p[6] == 0xFA && p[7] == 0xFA
}
func recvAck(h uintptr, op byte, tries int) ([]byte, error) {
	var last error
	for i := 0; i < tries; i++ {
		p, e := getFeature(h)
		if e == nil && isAck(p, op) {
			return p, nil
		}
		if e != nil {
			last = e
		} else {
			last = fmt.Errorf("unexpected response % X", p[:min(16, len(p))])
		}
		time.Sleep(100 * time.Millisecond)
	}
	return nil, fmt.Errorf("CMD%02X ACK not received: %v", op, last)
}
func sendCommand(h uintptr, p []byte, op byte) ([]byte, error) {
	if op == cmdCompareISPPassword {
		appendLog("[TX CMD02] ISP password [redacted]\r\n")
	} else {
		appendLog(fmt.Sprintf("[TX CMD%02X] % X\r\n", op, p[:16]))
	}
	if e := setFeature(h, p); e != nil {
		return nil, e
	}
	r, err := recvAck(h, op, 10)
	if err != nil {
		appendLog(fmt.Sprintf("[FAIL CMD%02X] %v\r\n", op, err))
	} else {
		appendLog(fmt.Sprintf("[RX CMD%02X] % X\r\n", op, r[:16]))
	}
	return r, err
}

func checksum16(data []byte) uint16 {
	var s uint32
	for i := 0; i < len(data); i += 2 {
		v := uint16(data[i])
		if i+1 < len(data) {
			v |= uint16(data[i+1]) << 8
		}
		s += uint32(v)
	}
	return uint16(s)
}

// resolveHFDTarget mirrors the official SonixFlasherC HFD reboot route:
// use the normal HFD application interface (MI_00) when it is present.
// No ISP/flash command is sent here; this target is used only for the HFD reboot request.
func resolveHFDTarget() (hidInfo, string, error) {
	if currentImageTarget() != targetGAM {
		return hidInfo{}, "", requireGMSWriteProfile()
	}
	xs := pathsFor(userPID)
	if len(xs) == 0 {
		return hidInfo{}, "", fmt.Errorf("0C45:8007 not found")
	}
	var mi00 []hidInfo
	for _, x := range xs {
		if strings.Contains(strings.ToLower(x.Path), "&mi_00") {
			mi00 = append(mi00, x)
		}
	}
	if len(mi00) == 1 {
		return mi00[0], "HFD USER / 8007 MI_00", nil
	}
	if len(mi00) > 1 {
		return hidInfo{}, "", fmt.Errorf("ambiguous HFD target: %d x 8007 MI_00", len(mi00))
	}
	if len(xs) == 1 {
		return xs[0], "HFD USER / 8007 (single HID)", nil
	}
	return hidInfo{}, "", fmt.Errorf("8007 present, but exact MI_00 not found among %d HID interfaces", len(xs))
}

func waitForROMBoot(timeout time.Duration) error {
	return waitForValidatedROMBoot(timeout, "HFD SOFTWARE BOOT")
}

func sendHFDSoftwareBoot(t hidInfo) error {
	if err := rejectGMSUserForGAM(t); err != nil {
		return err
	}
	// Official SonixFlasherC reboot type "hfd":
	// little-endian dwords 0x5A8942AA, 0xCC6271FF in a 64-byte Feature Report (Report ID 0).
	payload := make([]byte, reportSize)
	binary.LittleEndian.PutUint32(payload[0:4], 0x5A8942AA)
	binary.LittleEndian.PutUint32(payload[4:8], 0xCC6271FF)

	appendLog("[BOOT HFD] TX official HFD reboot: AA 42 89 5A FF 71 62 CC; remaining payload = 00.\r\n")
	h, e := openPath(t.Path, GENERIC_READ|GENERIC_WRITE)
	if e != nil {
		h, e = openPath(t.Path, GENERIC_WRITE)
	}
	if e != nil {
		return fmt.Errorf("HFD BOOT HID write-open failed: %w", e)
	}
	e = setFeature(h, payload)
	pCloseHandle.Call(h)
	if e != nil {
		return fmt.Errorf("HFD reboot Feature Report failed: %w", e)
	}
	if e = recordSuccessfulUSERBoot(targetGAM, t.Location); e != nil {
		return e
	}
	appendLog("[BOOT HFD] Request accepted; waiting for confirmed SN32F248B CMD01 on 7040 or in-place 8007.\r\n")
	return waitForROMBoot(15 * time.Second)
}

func waitForValidatedROMBoot(timeout time.Duration, source string) error {
	deadline := time.Now().Add(timeout)
	for time.Now().Before(deadline) {
		if shouldStop() {
			return fmt.Errorf("boot wait cancelled")
		}
		h, path, version, err := openBoot()
		if err == nil {
			pCloseHandle.Call(h)
			appendLog(fmt.Sprintf("[PASS] %s: %s; CMD01=% X; path=%s\r\n", source, ispMode(path), version[:16], path))
			return nil
		}
		if err == errAmbiguousNUM {
			return err
		}
		time.Sleep(250 * time.Millisecond)
	}
	logNUMTopology()
	return fmt.Errorf("%s: BOOT request sent, but SN32F24xB CMD01 was not confirmed on 0C45:7040 or in-place 0C45:8007 within %s; see saved log", source, timeout)
}

func qmkBootmagicRecovery() error {
	if len(qmkPaths()) == 0 {
		return fmt.Errorf("QMK recovery target 3434:FE0E not found")
	}
	appendLog("[QMK RECOVERY] Detected Keychron K8 QMK ANSI USER 3434:FE0E.\r\n")
	appendLog("[QMK RECOVERY] This exact non-VIA image has no host-triggered USB boot command. Official K8 flasher requires QK_BOOT/Fn+Esc; QMK Bootmagic is enabled at matrix row0/col0.\r\n")
	appendLog("[QMK RECOVERY] Starting physical Bootmagic finder. No CS/erase/program command is sent. PASS requires real 0C45:7040 + CMD01.\r\n")

	intro := "Обнаружена прошитая нами QMK Keychron K8: 3434:FE0E.\r\n\r\n" +
		"У этой non-VIA сборки нет удалённой USB-команды перехода в BOOT. Но в ней включён QMK Bootmagic: если при подключении удерживается физическая клавиша, попавшая на matrix[0][0], MCU сразу войдёт в ROM Boot 0C45:7040.\r\n\r\n" +
		"Флешер сейчас сам переберёт 21 физическую клавишу. Для каждого шага: ОТКЛЮЧИ numpad, зажми указанную клавишу, ПОДКЛЮЧИ numpad, подержи 2 секунды, отпусти и нажми OK.\r\n\r\n" +
		"CLEAN/FLASH/CS при этом НЕ выполняются."
	if message("MEDVED NUM FLASHER — QMK BOOT FINDER", intro, MB_OKCANCEL|MB_ICONINFORMATION) != IDOK {
		return fmt.Errorf("QMK Bootmagic finder cancelled")
	}

	keys := []string{
		"PLAY/PAUSE (верхняя левая)", "PREV", "NEXT", "MUTE",
		"NUM", "/", "*", "-",
		"7", "8", "9", "+",
		"4", "5", "6",
		"1", "2", "3",
		"0", ".", "ENTER",
	}
	for i, key := range keys {
		if shouldStop() {
			return fmt.Errorf("QMK Bootmagic finder cancelled")
		}
		prompt := fmt.Sprintf("QMK BOOT FINDER %d/%d\r\n\r\n1. ОТКЛЮЧИ numpad от USB.\r\n2. ЗАЖМИ клавишу: %s\r\n3. ПОДКЛЮЧИ numpad, продолжая держать клавишу ~2 секунды.\r\n4. Отпусти клавишу и нажми OK.\r\n\r\nФлешер проверит только появление 0C45:7040 + CMD01.", i+1, len(keys), key)
		if message("MEDVED NUM FLASHER — QMK BOOT FINDER", prompt, MB_OKCANCEL|MB_ICONINFORMATION) != IDOK {
			return fmt.Errorf("QMK Bootmagic finder cancelled at %s", key)
		}
		setStatus(fmt.Sprintf("QMK BOOT FINDER %d/%d — checking %s", i+1, len(keys), key))
		appendLog(fmt.Sprintf("[QMK FINDER] %02d/%02d checking physical key: %s\r\n", i+1, len(keys), key))
		if e := waitForValidatedROMBoot(4*time.Second, "QMK BOOTMAGIC "+key); e == nil {
			appendLog("[QMK FINDER] BOOTMAGIC KEY FOUND: " + key + "\r\n")
			message("MEDVED NUM FLASHER — QMK BOOT FOUND", "BOOT найден.\r\n\r\nФизическая клавиша Bootmagic: "+key+"\r\nROM BOOT: 0C45:7040\r\nCMD01: PASS", MB_OK|MB_ICONINFORMATION)
			return nil
		}
		if len(qmkPaths()) > 0 {
			appendLog("[QMK FINDER] returned to 3434:FE0E; this key is not Bootmagic matrix[0][0].\r\n")
		} else {
			appendLog("[QMK FINDER] neither validated 7040 nor 3434:FE0E currently visible; continuing only after next explicit reconnect step.\r\n")
		}
	}
	return fmt.Errorf("QMK Bootmagic finder exhausted all 21 physical keys; no validated 0C45:7040/CMD01 was observed")
}

func resolveUserTarget() (hidInfo, string, error) {
	xs := pathsFor(userPID)
	if len(xs) == 0 {
		return hidInfo{}, "", fmt.Errorf("0C45:8007 not found")
	}
	var mi []hidInfo
	for _, x := range xs {
		if strings.Contains(strings.ToLower(x.Path), "&mi_02") {
			mi = append(mi, x)
		}
	}
	if len(mi) == 1 {
		return mi[0], "STOCK DARK PROJECT / 8007 MI_02", nil
	}
	if len(mi) > 1 {
		return hidInfo{}, "", fmt.Errorf("ambiguous stock target: %d x 8007 MI_02", len(mi))
	}
	if len(xs) == 1 {
		return xs[0], "MEDVED USER / 8007", nil
	}
	return hidInfo{}, "", fmt.Errorf("ambiguous 0C45:8007 HID interfaces (%d), exact MI_02 not found", len(xs))
}

func openAndProbe(x hidInfo) (uintptr, string, []byte, error) {
	if err := allowBoundROMModel(targetGAM, x); err != nil {
		return 0, "", nil, err
	}
	if err := rejectGMSUserForGAM(x); err != nil {
		return 0, "", nil, err
	}
	h, e := openISPFeature(x)
	if e != nil {
		noteProbeFailure(x, e)
		return 0, "", nil, e
	}
	var r []byte
	e = setFeature(h, commandPayload(cmdGetFWVersion))
	if e == nil {
		r, e = recvAck(h, cmdGetFWVersion, 2)
	}
	if e != nil {
		noteProbeFailure(x, e)
	}
	if e == nil && validNUMISPIdentity(x, r) {
		appendLog(fmt.Sprintf("[ISP IDENTITY] %s; VID:PID=%04X:%04X usage=%04X:%04X feature=%d CMD01=% X\r\n", numISPIdentityName(r), x.VID, x.PID, x.UsagePage, x.Usage, x.FeatureLength, r[:16]))
		return h, x.Path, r, nil
	}
	pCloseHandle.Call(h)
	if e == nil {
		e = fmt.Errorf("CMD01 response/collection does not match a validated NUM profile: % X", r[:min(16, len(r))])
		noteProbeFailure(x, e)
	}
	return 0, "", nil, e
}

// openBoot deliberately implements the proven FIX16 dual boot-session resolver:
// 1) re-enumerated ROM Boot 0C45:7040; 2) in-place ISP on the current 0C45:8007 path.
var errAmbiguousNUM = fmt.Errorf("more than one SN32F24xB in BOOT: disconnect extra NUM devices")

func openBoot() (uintptr, string, []byte, error) {
	if currentImageTarget() != targetGAM {
		return 0, "", nil, requireGMSWriteProfile()
	}
	var found uintptr
	var path string
	var version []byte
	for _, x := range enumerateHID() {
		if x.VID != targetVID || (x.PID != bootPID && x.PID != userPID) {
			continue
		}
		if !eligibleNUMISP(x) {
			continue
		}
		if h, p, r, e := openAndProbe(x); e == nil {
			if found != 0 {
				pCloseHandle.Call(found)
				pCloseHandle.Call(h)
				return 0, "", nil, errAmbiguousNUM
			}
			found, path, version = h, p, r
		}
	}
	if found != 0 {
		return found, path, version, nil
	}
	return 0, "", nil, fmt.Errorf("no confirmed SN32F24xB ISP session on 0C45:7040 or 0C45:8007")
}

func sendMedvedFF13Boot(t hidInfo) error {
	if err := rejectGMSUserForGAM(t); err != nil {
		return err
	}
	// DEV006K+ dedicated control interface: Report ID 0, 64-byte Feature payload.
	payload := make([]byte, reportSize)
	copy(payload, []byte("MVDNBOOT"))
	appendLog("[BOOT MEDVED FF13] Read-only MVDN6KOK signature confirmed; TX Report ID 0 / MVDNBOOT.\r\n")

	h, e := openRW(t.Path)
	if e != nil {
		return fmt.Errorf("MEDVED FF13 BOOT HID open failed: %w", e)
	}
	e = setFeature(h, payload)
	pCloseHandle.Call(h)
	if e != nil {
		return fmt.Errorf("MEDVED FF13 MVDNBOOT transport failed: %w", e)
	}
	if e = recordSuccessfulUSERBoot(targetGAM, t.Location); e != nil {
		return e
	}
	appendLog("[BOOT MEDVED FF13] MVDNBOOT accepted; waiting for real 0C45:7040 + CMD01.\r\n")
	return waitForValidatedROMBoot(15*time.Second, "MEDVED FF13 SOFTWARE BOOT")
}

func sendMedvedLegacySWBoot(xs []hidInfo) error {
	for _, x := range xs {
		if err := rejectGMSUserForGAM(x); err != nil {
			return err
		}
	}
	payload := make([]byte, reportSize)
	copy(payload, []byte("MVDNBOOT"))
	var errs []string
	for _, x := range xs {
		h, e := openRW(x.Path)
		if e != nil {
			errs = append(errs, e.Error())
			continue
		}
		e = setFeatureReport(h, 1, payload)
		pCloseHandle.Call(h)
		if e == nil {
			if e = recordSuccessfulUSERBoot(targetGAM, x.Location); e != nil {
				return e
			}
			appendLog("[BOOT MEDVED LEGACY] Feature Report ID 1 / MVDNBOOT accepted; waiting for real 0C45:7040 + CMD01.\r\n")
			return waitForValidatedROMBoot(15*time.Second, "MEDVED LEGACY SOFTWARE BOOT")
		}
		errs = append(errs, e.Error())
	}
	if len(errs) == 0 {
		return fmt.Errorf("MEDVED SWBOOT HID collection not found")
	}
	return fmt.Errorf("MEDVED SWBOOT transport failed on all collections: %s", strings.Join(errs, "; "))
}

func enterBoot() error {
	if currentImageTarget() != targetGAM {
		return requireGMSWriteProfile()
	}
	// First: AUTO-DETECT an already active/proven ISP session. Do not send anything if already there.
	if h, p, r, e := openBoot(); e == nil {
		pCloseHandle.Call(h)
		mode := "IN-PLACE ISP 0C45:8007"
		if strings.Contains(strings.ToLower(p), "pid_7040") {
			mode = "ROM BOOT 0C45:7040"
		}
		appendLog(fmt.Sprintf("[BOOT AUTO] already active: %s; CMD01=% X\r\n", mode, r[:16]))
		return nil
	} else if e == errAmbiguousNUM {
		return e
	}

	// Recovery route for the exact Keychron K8 QMK ANSI image used in the current test.
	if len(qmkPaths()) > 0 {
		return qmkBootmagicRecovery()
	}

	// CURRENT MEDVED route: use only a collection that first answers the read-only
	// MVDN6KOK GET_FEATURE signature. This is the confirmed DEV006K+ FF13 transport.
	if xs := medvedFF13BootPaths(); len(xs) > 0 {
		appendLog(fmt.Sprintf("[BOOT AUTO] MEDVED FF13 firmware detected: %d matching HID collection(s).\r\n", len(xs)))
		if len(xs) != 1 {
			return fmt.Errorf("ambiguous MEDVED FF13 target: %d matching HID collections", len(xs))
		}
		return sendMedvedFF13Boot(xs[0])
	}

	// Preserve ALPHA 0.9 compatibility for the older MEDVED SAFE+SWBOOT 007 firmware.
	if xs := medvedLegacySWBootPaths(); len(xs) > 0 {
		appendLog(fmt.Sprintf("[BOOT AUTO] MEDVED legacy SWBOOT USER detected on %d HID collection(s).\r\n", len(xs)))
		return sendMedvedLegacySWBoot(xs)
	}

	// Preserve the original Dark Project firmware route unchanged:
	// HFD reboot magic on USER 0C45:8007 MI_00, Report ID 0.
	ht, hkind, he := resolveHFDTarget()
	if he != nil {
		appendLog("[BOOT HFD] original Dark Project target not resolved: " + he.Error() + "\r\n")
		return he
	}
	appendLog("[BOOT AUTO] original Dark Project HFD route detected: " + hkind + "\r\n")
	if he = sendHFDSoftwareBoot(ht); he != nil {
		appendLog("[BOOT HFD] original Dark Project route did not validate 7040: " + he.Error() + "\r\n")
		return he
	}
	return nil
}
func unlock(h uintptr) error {
	if currentImageTarget() != targetGAM {
		return requireGMSWriteProfile()
	}
	p := commandPayload(cmdCompareISPPassword)
	password, err := selectedISPPassword()
	if err != nil {
		return err
	}
	copy(p[4:8], password[:])
	_, e := sendCommand(h, p, cmdCompareISPPassword)
	if e != nil {
		return fmt.Errorf("ISP UNLOCK failed: %w", e)
	}
	appendLog("[PASS] CMD02 ISP UNLOCK accepted.\r\n")
	return nil
}
func ensureCS0(h uintptr, version []byte) error {
	if currentImageTarget() != targetGAM {
		return requireGMSWriteProfile()
	}
	if len(version) < 16 {
		return fmt.Errorf("short CMD01 response")
	}
	cs := binary.LittleEndian.Uint16(version[14:16])
	appendLog(fmt.Sprintf("[INFO] Code Security: 0x%04X.\r\n", cs))
	if cs == 0 {
		appendLog("[PASS] CS0 уже активен.\r\n")
		return nil
	}
	p := commandPayload(cmdSetEncryption)
	binary.LittleEndian.PutUint16(p[4:6], 0)
	binary.LittleEndian.PutUint16(p[6:8], 0)
	if _, e := sendCommand(h, p, cmdSetEncryption); e != nil {
		return fmt.Errorf("CS0 command failed: %w", e)
	}
	appendLog("[PASS] CS0 установлен.\r\n")
	return nil
}
func shouldStop() bool { uiMu.Lock(); defer uiMu.Unlock(); return stopRequested }
func program(h uintptr, fw []byte) error {
	if currentImageTarget() != targetGAM {
		return requireGMSWriteProfile()
	}
	uiMu.Lock()
	if stopRequested {
		uiMu.Unlock()
		return fmt.Errorf("STOP before CMD05; no program request sent")
	}
	programStarted = true
	uiMu.Unlock()
	chunks := len(fw) / reportSize
	expected := checksum16(fw)
	p := commandPayload(cmdEnableProgram)
	binary.LittleEndian.PutUint32(p[4:8], 0)
	binary.LittleEndian.PutUint32(p[8:12], uint32(chunks))
	if _, e := sendCommand(h, p, cmdEnableProgram); e != nil {
		return fmt.Errorf("PROGRAM enable failed: %w", e)
	}
	enable(hBtnStop, true)
	appendLog(fmt.Sprintf("[PROGRAM] %d bytes / %d chunks / checksum 0x%04X.\r\n", len(fw), chunks, expected))
	for i := 0; i < chunks; i++ {
		if e := setFeature(h, fw[i*reportSize:(i+1)*reportSize]); e != nil {
			return fmt.Errorf("chunk %d/%d: %w", i+1, chunks, e)
		}
		if (i+1)%16 == 0 {
			markFlashPage(i/16, 1)
		}
		if i%8 == 0 || i+1 == chunks {
			setProgress((i + 1) * 100 / chunks)
		}
	}
	done, e := recvAck(h, cmdEnableProgram, 25)
	if e != nil {
		return fmt.Errorf("final PROGRAM ACK: %w", e)
	}
	gotSum := binary.LittleEndian.Uint16(done[8:10])
	gotLast := binary.LittleEndian.Uint32(done[60:64])
	wantLast := binary.LittleEndian.Uint32(fw[len(fw)-4:])
	if gotLast != wantLast {
		return fmt.Errorf("last word mismatch: device 0x%08X != image 0x%08X", gotLast, wantLast)
	}
	if gotSum != expected {
		return fmt.Errorf("program checksum mismatch: device 0x%04X != image 0x%04X", gotSum, expected)
	}
	appendLog(fmt.Sprintf("[PASS] PROGRAM ACK: checksum 0x%04X, last 0x%08X.\r\n", gotSum, gotLast))
	cr, e := sendCommand(h, commandPayload(cmdGetChecksum), cmdGetChecksum)
	if e != nil {
		return fmt.Errorf("CMD06 verify failed: %w", e)
	}
	devSum := binary.LittleEndian.Uint16(cr[8:10])
	if devSum != expected {
		return fmt.Errorf("CMD06 checksum mismatch: device 0x%04X != image 0x%04X", devSum, expected)
	}
	appendLog(fmt.Sprintf("[SUM16 MATCH; NOT BYTE VERIFY] CMD06: 0x%04X.\r\n", devSum))
	return nil
}
func returnUser(h uintptr) error {
	if currentImageTarget() != targetGAM {
		return requireGMSWriteProfile()
	}
	if e := setFeature(h, commandPayload(cmdReturnUser)); e != nil {
		return e
	}
	appendLog("[RETURN] CMD07 отправлен.\r\n")
	return nil
}

func validateFirmware(path string) ([]byte, uint16, string, error) {
	return validateFirmwareForTarget(path, currentImageTarget())
}
func validateFirmwareForTarget(path string, target imageTarget) ([]byte, uint16, string, error) {
	if strings.ToLower(filepath.Ext(path)) != ".mdvd" {
		return nil, 0, "", fmt.Errorf("разрешён только формат MEDVED .mdvd")
	}
	info, e := os.Stat(path)
	if e != nil {
		return nil, 0, "", e
	}
	if !info.Mode().IsRegular() || info.Size() != 0x10000 {
		return nil, 0, "", fmt.Errorf("нужен обычный NUM .mdvd размером 65536 bytes; KD image запрещён")
	}
	b, e := os.ReadFile(path)
	if e != nil {
		return nil, 0, "", e
	}
	if len(b) != 0x10000 {
		return nil, 0, "", fmt.Errorf("SN32F24xB .mdvd должен быть 65536 bytes; получено %d", len(b))
	}
	sp := binary.LittleEndian.Uint32(b[0:4])
	rv := binary.LittleEndian.Uint32(b[4:8])
	if sp <= 0x20000000 || sp > 0x20002000 || sp&7 != 0 || rv < 193 || rv >= 0x10000 || (rv&1) == 0 {
		return nil, 0, "", fmt.Errorf("невалидный SN32F24xB vector table: SP=0x%08X RESET=0x%08X", sp, rv)
	}
	if e = validateImageTarget(target, b); e != nil {
		return nil, 0, "", e
	}
	sum := checksum16(b)
	sha := fmt.Sprintf("%x", sha256.Sum256(b))
	return b, sum, sha, nil
}
func loadFirmware(path string) error {
	uiMu.Lock()
	isBusy := busy
	uiMu.Unlock()
	if isBusy {
		return fmt.Errorf("операция выполняется; выбор образа временно недоступен")
	}
	target := currentImageTarget()
	abs, e := filepath.Abs(path)
	if e != nil {
		return e
	}
	b, sum, sha, e := validateFirmwareForTarget(abs, target)
	if e != nil {
		return e
	}
	uiMu.Lock()
	if activeImageTarget != target {
		uiMu.Unlock()
		return fmt.Errorf("модель изменена во время загрузки образа; выберите файл повторно")
	}
	selectedImageTarget = target
	selectedFirmware = abs
	selectedBytes = b
	selectedChecksum = sum
	selectedSHA = sha
	uiMu.Unlock()
	set(hFirmware, filepath.Base(abs))
	set(hFwInfo, fmt.Sprintf("65536 bytes   SUM16 0x%04X   SHA-256 %s", sum, sha[:16]+"…"))
	enable(hBtnFlash, target == targetGAM || (target == targetGMS && validateGMSProgramImage(b) == nil))
	appendLog(fmt.Sprintf("[FILE] %s\r\n[FILE] size=65536 SUM16=0x%04X SHA256=%s\r\n", abs, sum, sha))
	return nil
}
func autoLoadFirmware() {
	exe, e := os.Executable()
	if e != nil {
		return
	}
	ms, _ := filepath.Glob(filepath.Join(filepath.Dir(exe), "*.mdvd"))
	if len(ms) == 1 {
		_ = loadFirmware(ms[0])
	}
}
func browseFirmware() {
	buf := make([]uint16, 1024)
	filter := utf16.Encode([]rune("MEDVED Firmware (*.mdvd)\x00*.mdvd\x00\x00"))
	title := w("Выберите прошивку MEDVED (.mdvd)")
	def := w("mdvd")
	ofn := OPENFILENAMEW{LStructSize: uint32(unsafe.Sizeof(OPENFILENAMEW{})), HwndOwner: hwndMain, LpstrFilter: &filter[0], NFilterIndex: 1, LpstrFile: &buf[0], NMaxFile: uint32(len(buf)), LpstrTitle: title, Flags: OFN_FILEMUSTEXIST | OFN_PATHMUSTEXIST | OFN_HIDEREADONLY, LpstrDefExt: def}
	r, _, _ := pGetOpenFileNameW.Call(uintptr(unsafe.Pointer(&ofn)))
	if r == 0 {
		return
	}
	path := syscall.UTF16ToString(buf)
	if e := loadFirmware(path); e != nil {
		message("Ошибка прошивки", e.Error(), MB_OK|MB_ICONERROR)
	}
}
func message(title, text string, flags uintptr) int {
	r, _, _ := pMessageBoxW.Call(hwndMain, uintptr(unsafe.Pointer(w(text))), uintptr(unsafe.Pointer(w(title))), flags)
	return int(r)
}
func detect() {
	if currentImageTarget() == targetGMS {
		detectGMS()
		return
	}
	boots := pathsFor(bootPID)
	users := pathsFor(userPID)
	qmks := qmkPaths()
	if len(boots) > 0 {
		set(hDevice, fmt.Sprintf("ROM BOOT  0C45:7040   (%d HID) — AUTO DETECTED", len(boots)))
		setStatus("BOOT PRESENT — press BOOT / AUTO to validate CMD01")
		appendLog(fmt.Sprintf("[DETECT] BOOT topology: 0C45:7040 present: %d HID.\r\n", len(boots)))
		return
	}
	if len(users) > 0 {
		if xs := medvedFF13BootPaths(); len(xs) > 0 {
			set(hDevice, fmt.Sprintf("MEDVED USER  0C45:8007 — FF13 BOOT READY (%d)", len(xs)))
			setStatus("MEDVED FF13 SOFTWARE BOOT READY")
			appendLog(fmt.Sprintf("[DETECT] MEDVED FF13 / MVDN6KOK confirmed: %d matching HID collection(s).\r\n", len(xs)))
			return
		}
		if xs := medvedLegacySWBootPaths(); len(xs) > 0 {
			set(hDevice, fmt.Sprintf("MEDVED USER  0C45:8007 — LEGACY SWBOOT (%d)", len(xs)))
			setStatus("MEDVED LEGACY SOFTWARE BOOT READY")
			appendLog(fmt.Sprintf("[DETECT] MEDVED SWBOOT 0.0.7 detected: %d matching HID collection(s).\r\n", len(xs)))
			return
		}
		if _, kind, e := resolveHFDTarget(); e == nil {
			set(hDevice, fmt.Sprintf("USER  0C45:8007 — %s", kind))
			setStatus("DARK PROJECT USER — BOOT / AUTO READY")
			appendLog("[DETECT] 0C45:8007 route: " + kind + ".\r\n")
			return
		}
		set(hDevice, fmt.Sprintf("USER  0C45:8007   (%d HID)", len(users)))
		setStatus("USER FOUND — TARGET ROUTE AMBIGUOUS")
		appendLog(fmt.Sprintf("[DETECT] 0C45:8007 present: %d HID; route ambiguous.\r\n", len(users)))
		return
	}
	if len(qmks) > 0 {
		set(hDevice, fmt.Sprintf("QMK USER  3434:FE0E   (%d HID) — K8 RECOVERY IMAGE", len(qmks)))
		setStatus("QMK USER — BOOT / AUTO RECOVERY READY")
		appendLog(fmt.Sprintf("[DETECT] QMK recovery image 3434:FE0E present: %d HID. BOOT/AUTO will start QMK Bootmagic finder.\r\n", len(qmks)))
		return
	}
	set(hDevice, "NUMPAD NOT FOUND")
	setStatus("WAITING FOR 8007 / 7040 / QMK 3434:FE0E")
	appendLog("[DETECT] NUMPAD 0C45:8007 / 0C45:7040 / QMK 3434:FE0E not found.\r\n")
}
func flashWorker() {
	defer finishOperation()
	if currentImageTarget() == targetGMS {
		gmsFlashWorker()
		return
	}
	if err := allowSelectedImageWrite(); err != nil {
		setStatus(err.Error())
		appendLog("[BLOCKED] " + err.Error() + "\r\n")
		return
	}
	uiMu.Lock()
	fw := append([]byte(nil), selectedBytes...)
	path := selectedFirmware
	stopRequested = false
	programStarted = false
	uiMu.Unlock()
	if len(fw) != 0x10000 {
		message("MEDVED NUM FLASHER", "Сначала выберите корректный .mdvd.", MB_OK|MB_ICONWARNING)
		return
	}
	if message("MEDVED NUM FLASHER — FLASH", fmt.Sprintf("Прошить NUMPAD?\r\n\r\n%s\r\n\r\nTarget: GK8411W / SN32F24xB / CS0\r\nUSER: 0C45:8007\r\nBOOT: 0C45:7040\r\n\r\nПереход в BOOT будет выполнен программно.", filepath.Base(path)), MB_OKCANCEL|MB_ICONWARNING) != IDOK {
		return
	}
	setBusy(true)
	resetFlashMap()
	setProgress(0)
	setStatus("STARTING FLASH")
	appendLog("\r\n=== FLASH START ===\r\n")
	resetNUMProbeLog()
	if shouldStop() {
		setStatus("CANCELLED")
		appendLog("[STOP] Cancelled before boot.\r\n")
		return
	}
	setStatus("SOFTWARE BOOT -> 7040")
	if e := enterBoot(); e != nil {
		setStatus("BOOT FAILED")
		appendLog("[FAIL] " + e.Error() + "\r\n")
		messageLater("BOOT FAILED", e.Error(), MB_OK|MB_ICONERROR)
		return
	}
	if shouldStop() {
		setStatus("CANCELLED IN ROM BOOT")
		appendLog("[STOP] Cancelled before unlock/program; device remains in ROM Boot.\r\n")
		return
	}
	h, p, vr, e := openBoot()
	if e != nil {
		setStatus("ROM BOOT PROBE FAILED")
		appendLog("[FAIL] " + e.Error() + "\r\n")
		return
	}
	defer func() {
		if h != 0 {
			pCloseHandle.Call(h)
		}
	}()
	appendLog(fmt.Sprintf("[PASS] SN32F24xB CMD01: % X\r\n", vr[:16]))
	_ = p
	setStatus("ISP UNLOCK")
	if e = unlock(h); e != nil {
		setStatus("UNLOCK FAILED")
		appendLog("[FAIL] " + e.Error() + "\r\n")
		return
	}
	if shouldStop() {
		setStatus("CANCELLED AFTER UNLOCK")
		appendLog("[STOP] Cancelled before CS0/PROGRAM; device remains in ROM Boot.\r\n")
		return
	}
	setStatus("CHECK CS0")
	if e = ensureCS0(h, vr); e != nil {
		setStatus("CS0 FAILED")
		appendLog("[FAIL] " + e.Error() + "\r\n")
		return
	}
	setStatus("PROGRAMMING — DO NOT DISCONNECT")
	appendLog("[PROGRAM] STOP will be accepted at the end of the committed CMD05 stream; no unproven abort opcode.\r\n")
	if e = program(h, fw); e != nil {
		setStatus("PROGRAM FAILED — KEEP DEVICE CONNECTED")
		appendLog("[FAIL] " + e.Error() + "\r\n")
		messageLater("PROGRAM FAILED", e.Error()+"\r\n\r\nНе отключайте NUMPAD: он оставлен в ROM Boot для повторной прошивки.", MB_OK|MB_ICONERROR)
		return
	}
	if shouldStop() {
		setStatus("STOPPED IN ISP — SUM16 MATCH, NO BYTE VERIFY")
		appendLog("[STOP] CMD05 complete; SUM16 matched; CMD07 not sent. No automatic resume.\r\n")
		return
	}
	setStatus("SUM16 MATCH (LIMITED) — RETURN USER")
	if e = returnUser(h); e != nil {
		appendLog("[WARN] CMD07: " + e.Error() + "\r\n")
	}
	pCloseHandle.Call(h)
	h = 0
	deadline := time.Now().Add(12 * time.Second)
	for time.Now().Before(deadline) {
		if len(pathsFor(userPID)) > 0 {
			setProgress(100)
			setStatus("FLASH COMPLETE — 0C45:8007")
			appendLog("[PASS] 0C45:8007 returned. FLASH COMPLETE.\r\n=== FLASH END ===\r\n")
			messageLater("MEDVED NUM FLASHER", "Прошивка завершена. NUMPAD вернулся как 0C45:8007.", MB_OK|MB_ICONINFORMATION)
			detect()
			return
		}
		time.Sleep(120 * time.Millisecond)
	}
	setStatus("SUM16 MATCH (LIMITED) — USER NOT OBSERVED")
	appendLog("[WARN] PROGRAM ACK/SUM16 MATCH (LIMITED), CMD07 sent, but 0C45:8007 not observed in 12s.\r\n")
}
func cleanWorker() {
	defer finishOperation()
	if currentImageTarget() != targetGAM {
		setStatus(requireGMSWriteProfile().Error())
		return
	}
	uiMu.Lock()
	stopRequested = false
	programStarted = false
	uiMu.Unlock()
	setBusy(true)
	resetFlashMap()
	setProgress(0)
	setStatus("CLEAN — ENTERING BOOT")
	appendLog("\r\n=== CLEAN START ===\r\n")
	resetNUMProbeLog()
	appendLog("[CLEAN] Goal: blank 64 KiB USER flash only; ROM Boot is not modified. SN32F24xB uses the proven CMD05 family program path, no CMD04.\r\n")

	if e := enterBoot(); e != nil {
		setStatus("CLEAN BOOT FAILED")
		appendLog("[FAIL] " + e.Error() + "\r\n")
		messageLater("CLEAN FAILED", e.Error(), MB_OK|MB_ICONERROR)
		return
	}
	if shouldStop() {
		setStatus("CLEAN CANCELLED")
		appendLog("[STOP] CLEAN cancelled before unlock/program.\r\n")
		return
	}
	h, _, vr, e := openBoot()
	if e != nil {
		setStatus("CLEAN ISP PROBE FAILED")
		appendLog("[FAIL] " + e.Error() + "\r\n")
		return
	}
	defer func() {
		if h != 0 {
			pCloseHandle.Call(h)
		}
	}()
	appendLog(fmt.Sprintf("[PASS] CLEAN CMD01: % X\r\n", vr[:16]))
	setStatus("CLEAN — ISP UNLOCK")
	if e = unlock(h); e != nil {
		setStatus("CLEAN UNLOCK FAILED")
		appendLog("[FAIL] " + e.Error() + "\r\n")
		return
	}
	setStatus("CLEAN — CHECK CS0")
	if e = ensureCS0(h, vr); e != nil {
		setStatus("CLEAN CS0 FAILED")
		appendLog("[FAIL] " + e.Error() + "\r\n")
		return
	}
	blank := make([]byte, 0x10000)
	for i := range blank {
		blank[i] = 0xFF
	}
	appendLog(fmt.Sprintf("[CLEAN] Blank image: 65536 x FF, expected SUM16=0x%04X.\r\n", checksum16(blank)))
	setStatus("CLEANING USER FLASH — DO NOT DISCONNECT")
	if e = program(h, blank); e != nil {
		setStatus("CLEAN FAILED — KEEP DEVICE CONNECTED")
		appendLog("[FAIL] " + e.Error() + "\r\n")
		messageLater("CLEAN FAILED", e.Error()+"\r\n\r\nNUMPAD remains in ISP/ROM Boot for recovery.", MB_OK|MB_ICONERROR)
		return
	}
	pCloseHandle.Call(h)
	h = 0
	setProgress(100)
	setStatus("CLEAN PASS — USER FLASH BLANK / BOOT PRESERVED")
	appendLog("[PASS] USER SUM16 matches FF image (0x8000); individual bytes NOT verified. ROM Boot remains untouched. CMD07 intentionally NOT sent; device is left in BOOT/ISP ready for flashing.\r\n=== CLEAN END ===\r\n")
	messageLater("MEDVED NUM FLASHER — CLEAN", "USER flash очищена. ROM Boot сохранён. Устройство оставлено в BOOT/ISP и готово к прошивке .mdvd.", MB_OK|MB_ICONINFORMATION)
}

func bootWorker() {
	defer finishOperation()
	if currentImageTarget() == targetGMS {
		gmsBootWorker()
		return
	}
	if currentImageTarget() != targetGAM {
		setStatus(requireGMSWriteProfile().Error())
		return
	}
	uiMu.Lock()
	stopRequested = false
	uiMu.Unlock()
	setBusy(true)
	resetFlashMap()
	setProgress(0)
	setStatus("BOOT AUTO-DETECT / SOFTWARE BOOT")
	appendLog("\r\n=== BOOT AUTO START ===\r\n")
	resetNUMProbeLog()
	if e := enterBoot(); e != nil {
		setStatus("BOOT FAILED")
		appendLog("[FAIL] " + e.Error() + "\r\n=== BOOT AUTO END ===\r\n")
		messageLater("BOOT FAILED", e.Error(), MB_OK|MB_ICONERROR)
		detect()
		return
	}
	h, p, vr, e := openBoot()
	if e != nil {
		setStatus("BOOT DETECTED BUT CMD01 VALIDATION FAILED")
		appendLog("[FAIL] " + e.Error() + "\r\n")
		return
	}
	pCloseHandle.Call(h)
	mode := "IN-PLACE ISP 0C45:8007"
	if strings.Contains(strings.ToLower(p), "pid_7040") {
		mode = "ROM BOOT 0C45:7040"
	}
	setProgress(100)
	set(hDevice, mode)
	setStatus("BOOT READY — CMD01 PASS")
	appendLog(fmt.Sprintf("[PASS] BOOT READY: %s; CMD01=% X\r\n=== BOOT AUTO END ===\r\n", mode, vr[:16]))
	messageLater("MEDVED NUM FLASHER", "BOOT подтверждён: "+mode+"\r\nCMD01 PASS.", MB_OK|MB_ICONINFORMATION)
}

func startBoot() {
	if !beginOperation() {
		return
	}
	go bootWorker()
}
func startClean() {
	uiMu.Lock()
	if busy {
		uiMu.Unlock()
		return
	}
	uiMu.Unlock()
	if message("MEDVED NUM FLASHER — CLEAN", "Очистить ВСЮ USER flash NUMPAD (64 KiB) до 0xFF?\r\n\r\nROM Boot SN32F24xB не изменяется.\r\nПосле CLEAN устройство останется в BOOT/ISP.\r\n\r\nПродолжить?", MB_OKCANCEL|MB_ICONWARNING) != IDOK {
		return
	}
	if !beginOperation() {
		return
	}
	go cleanWorker()
}

func startFlash() {
	if !beginOperation() {
		return
	}
	go flashWorker()
}
func requestStop() {
	uiMu.Lock()
	if !busy {
		uiMu.Unlock()
		return
	}
	stopRequested = true
	atomicStream := programStarted
	uiMu.Unlock()
	if atomicStream {
		appendLog("[STOP] Accepted: completing the committed CMD05 payload and checksum; will remain in ISP, without CMD07 or automatic resume.\r\n")
		setStatus("STOP PENDING — COMPLETE CMD05, STAY ISP")
	} else {
		appendLog("[STOP] Requested before PROGRAM.\r\n")
		setStatus("STOP REQUESTED")
	}
}

func drawButton(di *DRAWITEMSTRUCT) {
	brush := brButton
	if di.ItemState&ODS_SELECTED != 0 {
		brush = brButtonPressed
	}
	pFillRect.Call(di.HDC, uintptr(unsafe.Pointer(&di.RcItem)), brush)
	accent := color(79, 101, 120)
	switch di.CtlID {
	case idFlash:
		accent = color(38, 134, 217)
	case idClean:
		accent = color(190, 92, 44)
	case idRead:
		accent = color(48, 126, 194)
	case idVerify:
		accent = color(79, 198, 106)
	case idSaveLog:
		accent = color(177, 144, 73)
	case idStop:
		accent = color(240, 68, 68)
	}
	edge, _, _ := pCreateSolidBrush.Call(accent)
	pFrameRect.Call(di.HDC, uintptr(unsafe.Pointer(&di.RcItem)), edge)
	pDeleteObject.Call(edge)
	pSetBkMode.Call(di.HDC, TRANSPARENT)
	tc := color(235, 235, 235)
	if di.CtlID == idClean {
		tc = color(255, 150, 150)
	}
	if di.ItemState&ODS_DISABLED != 0 {
		tc = color(110, 110, 110)
	}
	pSetTextColor.Call(di.HDC, tc)
	buf := make([]uint16, 128)
	n, _, _ := pGetWindowTextW.Call(di.HwndItem, uintptr(unsafe.Pointer(&buf[0])), uintptr(len(buf)))
	if n > 0 {
		pDrawTextW.Call(di.HDC, uintptr(unsafe.Pointer(&buf[0])), n, uintptr(unsafe.Pointer(&di.RcItem)), DT_CENTER|DT_VCENTER|DT_SINGLELINE)
	}
}
func drawProgress(di *DRAWITEMSTRUCT) {
	pFillRect.Call(di.HDC, uintptr(unsafe.Pointer(&di.RcItem)), brPanel)
	r := di.RcItem
	uiMu.Lock()
	v := progressValue
	uiMu.Unlock()
	w := r.Right - r.Left - 2
	r.Left++
	r.Top++
	r.Bottom--
	r.Right = r.Left + int32(int(w-2)*v/100)
	if r.Right > r.Left {
		pFillRect.Call(di.HDC, uintptr(unsafe.Pointer(&r)), brProgress)
	}
	pFrameRect.Call(di.HDC, uintptr(unsafe.Pointer(&di.RcItem)), brBorder)
	txt := fmt.Sprintf("%d%%", v)
	u := utf16.Encode([]rune(txt))
	pSetBkMode.Call(di.HDC, TRANSPARENT)
	pSetTextColor.Call(di.HDC, color(255, 255, 255))
	rr := di.RcItem
	pDrawTextW.Call(di.HDC, uintptr(unsafe.Pointer(&u[0])), uintptr(len(u)), uintptr(unsafe.Pointer(&rr)), DT_CENTER|DT_VCENTER|DT_SINGLELINE)
}
func wndProc(hwnd uintptr, msg uint32, wp, lp uintptr) uintptr {
	switch msg {
	case 0x031A: // WM_THEMECHANGED: retain the explicit dark caption.
		applyNUMDarkCaption(hwnd)
	case WM_PAINT:
		paintNUMWindow(hwnd)
		return 0
	case WM_COMMAND:
		command := int(wp & 0xffff)
		if !isButtonClickNotification(wp, lp, commandButtonHandle(command)) {
			return 0
		}
		switch command {
		case idTargetGAM:
			selectImageTarget(targetGAM)
		case idTargetGMS:
			selectImageTarget(targetGMS)
		case idSaveLog:
			saveNUMLog()
		case idClearLog:
			uiMu.Lock()
			logText = ""
			uiMu.Unlock()
			setNow(hLog, "")
		case idDetect:
			detect()
		case idBoot:
			startBoot()
		case idBrowse:
			browseFirmware()
		case idFlash:
			startFlash()
		case idClean:
			startClean()
		case idRead:
			startRead(false)
		case idVerify:
			startRead(true)
		case idStop:
			requestStop()
		}
		return 0
	case WM_APP_UI:
		for {
			select {
			case fn := <-uiQueue:
				if fn != nil {
					fn()
				}
			default:
				return 0
			}
		}
	case WM_DRAWITEM:
		di := (*DRAWITEMSTRUCT)(unsafe.Pointer(lp))
		if di.CtlID == idProgress {
			drawProgress(di)
		} else {
			drawButton(di)
		}
		return 1
	case WM_CTLCOLORSTATIC:
		hdc := wp
		pSetTextColor.Call(hdc, color(225, 225, 225))
		if lp == hStatus {
			pSetBkColor.Call(hdc, color(11, 18, 26))
			return brBlack
		}
		pSetBkColor.Call(hdc, color(16, 27, 39))
		return brPanel
	case WM_CTLCOLOREDIT:
		hdc := wp
		pSetTextColor.Call(hdc, color(231, 237, 243))
		pSetBkColor.Call(hdc, color(8, 17, 25))
		return brBlack
	case WM_CLOSE:
		uiMu.Lock()
		isBusy := busy
		uiMu.Unlock()
		if isBusy {
			message("MEDVED NUM FLASHER", "Прошивка/переход выполняется. Закрытие окна заблокировано до завершения текущего этапа.", MB_OK|MB_ICONWARNING)
			return 0
		}
		gmsClearBinding()
	case WM_DESTROY:
		gmsClearBinding()
		pPostQuitMessage.Call(0)
		return 0
	}
	r, _, _ := pDefWindowProcW.Call(hwnd, uintptr(msg), wp, lp)
	return r
}

func main() { nativeBoot019Main() }
