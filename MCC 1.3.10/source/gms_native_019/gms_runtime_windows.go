//go:build windows

package main

// SOURCE-ONLY implementation requested by the human: "и доработать наш
// флешер MEDVED_NUM_FLASHER_ALPHA_0.14, так чтобы он мог прошивать нампад gms".
// See inputs/USER_TASK_20261028.txt item5. Editing/building this file does not
// execute GUI/HID or firmware programming. No device operation is run by tests.

import (
	"crypto/sha256"
	"fmt"
	"path/filepath"
	"strings"
	"time"
	"unsafe"
)

type gmsUserCandidate struct {
	Info    hidInfo
	Markers gmsUSBMarkers
}
type gmsSessionBinding struct {
	Source       gmsUserCandidate
	HFDSubmitted bool
	DirectROM    bool
	ROM          hidInfo
	Handle       uintptr
	ROMPreflight []byte
}

// Memory-only session. Holding the validated ROM handle across BOOT -> FLASH
// prevents silently reopening a replacement device at a reused HID path.
var gmsCurrentBinding *gmsSessionBinding

func gmsClearBinding() {
	uiMu.Lock()
	previous := gmsCurrentBinding
	gmsCurrentBinding = nil
	uiMu.Unlock()
	if previous != nil && previous.Handle != 0 {
		pCloseHandle.Call(previous.Handle)
		previous.Handle = 0
		previous.ROMPreflight = nil
	}
}
func gmsStoreBinding(binding *gmsSessionBinding) {
	gmsClearBinding()
	uiMu.Lock()
	gmsCurrentBinding = binding
	uiMu.Unlock()
}
func gmsBindingSnapshot() *gmsSessionBinding {
	uiMu.Lock()
	defer uiMu.Unlock()
	return gmsCurrentBinding
}

func gmsHandleIdentity(h uintptr) (hidInfo, error) {
	var a HIDDAttributes
	a.Size = uint32(unsafe.Sizeof(a))
	ok, _, _ := pHidDGetAttributes.Call(h, uintptr(unsafe.Pointer(&a)))
	if ok == 0 {
		return hidInfo{}, fmt.Errorf("held HID attributes unavailable")
	}
	var preparsed uintptr
	ok, _, _ = hid.NewProc("HidD_GetPreparsedData").Call(h, uintptr(unsafe.Pointer(&preparsed)))
	if ok == 0 {
		return hidInfo{}, fmt.Errorf("held HID descriptor unavailable")
	}
	defer hid.NewProc("HidD_FreePreparsedData").Call(preparsed)
	var caps [32]uint16
	status, _, _ := hid.NewProc("HidP_GetCaps").Call(preparsed, uintptr(unsafe.Pointer(&caps[0])))
	if uint32(status) != 0x00110000 {
		return hidInfo{}, fmt.Errorf("held HID capabilities unavailable")
	}
	return hidInfo{VID: a.VendorID, PID: a.ProductID, Version: a.VersionNumber, Usage: caps[0], UsagePage: caps[1], FeatureLength: caps[4]}, nil
}

func gmsFindUniqueUser(requireNew bool) (gmsUserCandidate, error) {
	var users []gmsUserCandidate
	for _, x := range enumerateHID() {
		var markers gmsUSBMarkers
		if eligibleGMSUser(x) {
			if requireNew {
				continue
			}
		} else if possibleNewGMSUser(x) {
			var err error
			markers, err = readGMSUSBMarkers(x)
			if err != nil {
				return gmsUserCandidate{}, fmt.Errorf("8007 USER identity unresolved: %w", err)
			}
			if !validGMSUSBMarkers(markers) {
				if hasGMSUSBMarker(markers) {
					return gmsUserCandidate{}, fmt.Errorf("unsupported GMS USER marker/version")
				}
				continue
			}
		} else {
			continue
		}
		if x.Location == "" || x.PhysicalInstance == "" || x.LocationError != "" {
			return gmsUserCandidate{}, fmt.Errorf("GMS physical USB port unavailable: %s", x.LocationError)
		}
		users = append(users, gmsUserCandidate{x, markers})
	}
	if len(users) != 1 {
		return gmsUserCandidate{}, fmt.Errorf("нужен один GMS в обычном USER-режиме; найдено%d. Уже активный BOOT без сохранённой привязки не прошивается", len(users))
	}
	return users[0], nil
}

func gmsSubmitBoundHFD() (*gmsSessionBinding, error) {
	user, err := gmsFindUniqueUser(false)
	if err != nil {
		return nil, err
	}
	if nativeExpectedUserPath != "" && !strings.EqualFold(nativeExpectedUserPath, user.Info.Path) {
		return nil, fmt.Errorf("GMS USER changed after settings capture; BOOT not submitted")
	}
	if shouldStop() {
		return nil, fmt.Errorf("STOP before GMS BOOT")
	}
	h, err := openGMSUser(user.Info.Path)
	if err != nil {
		return nil, err
	}
	defer pCloseHandle.Call(h)
	actual, err := gmsHandleIdentity(h)
	if err != nil || actual.VID != user.Info.VID || actual.PID != user.Info.PID || actual.FeatureLength != 65 || actual.UsagePage != 0xff13 || actual.Usage != 1 {
		return nil, fmt.Errorf("GMS USER changed before BOOT; no request submitted")
	}
	if actual.PID == 0x8007 {
		markers, e := gmsUSBMarkersOnHandle(h)
		if e != nil || !validGMSUSBMarkers(markers) {
			return nil, fmt.Errorf("GMS GET identity lost before BOOT")
		}
		user.Markers = markers
	}
	gmsClearBinding()
	payload := make([]byte, 64)
	copy(payload, []byte{0xaa, 0x42, 0x89, 0x5a, 0xff, 0x71, 0x62, 0xcc})
	if err = setFeature(h, payload); err != nil {
		return nil, fmt.Errorf("GMS HFD failed; no ROM binding created: %w", err)
	}
	if err = recordSuccessfulUSERBoot(targetGMS, user.Info.Location); err != nil {
		return nil, err
	}
	binding := &gmsSessionBinding{Source: user, HFDSubmitted: true}
	gmsStoreBinding(binding)
	appendLog(fmt.Sprintf("[GMS BIND] HFD Feature accepted by Windows on USER %04X:%04X path=%s physical=%s location=%s; waiting for CMD01 on this bound path or same-port ROM7040.\r\n", actual.VID, actual.PID, user.Info.Path, user.Info.PhysicalInstance, user.Info.Location))
	// Original HFD418190 ends with delay4112D0(10) before CMD01.
	time.Sleep(10 * time.Millisecond)
	return binding, nil
}

func gmsProbeROMHandle(binding *gmsSessionBinding, candidate hidInfo, h uintptr) ([]byte, error) {
	if _, err := gmsSessionISPCandidate(binding, candidate); err != nil {
		return nil, err
	}
	actual, err := gmsHandleIdentity(h)
	if err != nil {
		return nil, err
	}
	if err = gmsValidateHeldISPIdentity(binding, candidate, actual); err != nil {
		return nil, err
	}
	request := gmsISPCommand(1)
	if err = setFeature(h, request[:]); err != nil {
		return nil, fmt.Errorf("CMD01 SET: %w", err)
	}
	// Original40E250(10): Sleep10 plus a subsequent timed10ms wait.
	time.Sleep(20 * time.Millisecond)
	reply, err := getFeature(h)
	if err != nil {
		return nil, fmt.Errorf("CMD01 GET: %w", err)
	}
	if binding.DirectROM {
		err = gmsValidateIdleReply(reply)
	} else {
		err = gmsValidateROMIdentity(reply)
	}
	if err != nil {
		return nil, fmt.Errorf("%w; actual CMD01[%d]=% X", err, len(reply), reply[:min(16, len(reply))])
	}
	return reply, nil
}

func gmsFindBoundROM(binding *gmsSessionBinding) error {
	if binding == nil || !binding.HFDSubmitted || binding.Source.Info.Location == "" {
		return fmt.Errorf("GMS ISP has no successful USER HFD binding")
	}
	var found uintptr
	var selected hidInfo
	var selectedMode string
	var freshReply []byte
	var failures gmsBindingFailures
	romCount, sourceCount := 0, 0
	for _, x := range enumerateHID() {
		isROM := x.VID == 0x0c45 && x.PID == 0x7040
		isSource := x.Path == binding.Source.Info.Path
		if !isROM && !isSource {
			continue
		}
		if isROM {
			romCount++
		}
		if isSource {
			sourceCount++
		}
		description := gmsISPDescription(x)
		mode, err := gmsSessionISPCandidate(binding, x)
		if err != nil {
			failures.Add(description + ": " + err.Error())
			continue
		}
		if err = allowBoundROMModel(targetGMS, x); err != nil {
			failures.Add(description + ": " + err.Error())
			continue
		}
		var h uintptr
		var openFailures gmsBindingFailures
		for _, plan := range sonixROMOpenPlan() {
			h, err = openPathShare(x.Path, plan.access, plan.share)
			if err == nil {
				break
			}
			openFailures.Add(fmt.Sprintf("access=%08X share=%d: %v", plan.access, plan.share, err))
			h = 0
		}
		if h == 0 {
			failures.Add(description + ": open failed: " + openFailures.String())
			continue
		}
		reply, err := gmsProbeROMHandle(binding, x, h)
		if err != nil {
			pCloseHandle.Call(h)
			failures.Add(description + ": " + err.Error())
			continue
		}
		if found != 0 {
			pCloseHandle.Call(found)
			pCloseHandle.Call(h)
			return fmt.Errorf("multiple validated ISP collections at bound USB port")
		}
		found, selected, selectedMode = h, x, mode
		freshReply = append([]byte(nil), reply...)
	}
	if found == 0 {
		return fmt.Errorf("CMD01 not confirmed; ROM7040 enumerated=%d, exact bound USER path enumerated=%d; %s", romCount, sourceCount, failures.String())
	}
	binding.Handle, binding.ROM = found, selected
	binding.ROMPreflight = freshReply
	appendLog(fmt.Sprintf("[GMS ISP BOUND] %s location=%s path=%s usage=%04X:%04X Feature65 full CMD01=00000320.\r\n", selectedMode, selected.Location, selected.Path, selected.UsagePage, selected.Usage))
	return nil
}

func gmsReadyBinding() (*gmsSessionBinding, error) {
	binding := gmsBindingSnapshot()
	if binding != nil && binding.Handle != 0 {
		var current hidInfo
		var currentError error
		if binding.DirectROM {
			current, currentError = gmsFindDirectROM(binding.ROM.Path)
		} else {
			for _, x := range enumerateHID() {
				if x.Path == binding.ROM.Path {
					current = x
					break
				}
			}
		}
		if currentError == nil {
			_, currentError = gmsSessionISPCandidate(binding, current)
		}
		if currentError == nil && current.PhysicalInstance != binding.ROM.PhysicalInstance {
			currentError = fmt.Errorf("physical USB instance changed from %s to %s", binding.ROM.PhysicalInstance, current.PhysicalInstance)
		}
		if currentError != nil {
			gmsClearBinding()
			return nil, fmt.Errorf("bound GMS ISP disappeared or changed: %v", currentError)
		}
		if binding.DirectROM {
			initial, err := getFeature(binding.Handle)
			if err == nil {
				err = gmsValidateIdleReply(initial)
			}
			if err != nil {
				gmsClearBinding()
				return nil, fmt.Errorf("held GMS ROM is not idle: %w", err)
			}
		}
		reply, probeError := gmsProbeROMHandle(binding, current, binding.Handle)
		if probeError != nil {
			gmsClearBinding()
			return nil, fmt.Errorf("held ISP handle invalid; no replacement/reopen: %w", probeError)
		}
		binding.ROMPreflight = append([]byte(nil), reply...)
		return binding, nil
	}
	var err error
	if binding == nil {
		binding, err = gmsSubmitBoundHFD()
		if err != nil {
			return nil, err
		}
	}
	deadline := time.Now().Add(15 * time.Second)
	for time.Now().Before(deadline) {
		if shouldStop() {
			gmsClearBinding()
			return nil, fmt.Errorf("STOP while binding GMS ISP")
		}
		if err = gmsFindBoundROM(binding); err == nil {
			return binding, nil
		}
		time.Sleep(200 * time.Millisecond)
	}
	gmsClearBinding()
	return nil, fmt.Errorf("GMS ISP at %s not confirmed in 15 s: %v", binding.Source.Info.Location, err)
}

func gmsBootWorker() {
	setStatus("GMS: привязка USER к USB-порту и переход в BOOT")
	if _, err := gmsReadyBinding(); err != nil {
		setStatus("GMS: режим прошивки не подтверждён: " + err.Error())
		appendLog("[GMS BOOT FAIL] " + err.Error() + "\r\n")
		return
	}
	setStatus("GMS — режим прошивки. Можно записать выбранный образ")
}

func gmsNextBoundAction(plan *gmsISPCandidatePlan) (gmsISPAction, error) {
	// Serialize STOP with the CMD05 commit. requestStop uses this same mutex:
	// a STOP accepted before commit prevents CMD05; after commit it is deferred.
	// Only pure host computation runs under this lock, never a HID call.
	uiMu.Lock()
	defer uiMu.Unlock()
	if stopRequested {
		plan.RequestStop()
	}
	action, err := plan.Action()
	if err == nil && plan.started {
		programStarted = true
	}
	return action, err
}

func gmsRunBoundPlan(binding *gmsSessionBinding, image []byte) (gmsISPReceipt, error) {
	// Consume only the fresh CMD01 reply obtained for this same held handle.
	if binding == nil || binding.Handle == 0 {
		return gmsISPReceipt{}, fmt.Errorf("missing held GMS ROM handle")
	}
	preflight := binding.ROMPreflight
	binding.ROMPreflight = nil
	appendLog(fmt.Sprintf("[GMS CMD01] % X; original plain-mode CMD03 preserves bytes12..13 and clears bytes14..15.\r\n", preflight[:min(16, len(preflight))]))
	plan, err := newGMSPlanFromFreshPreflight(image, preflight)
	if err != nil {
		return gmsISPReceipt{}, err
	}
	for !plan.Done() {
		action, nextError := gmsNextBoundAction(plan)
		if nextError != nil {
			r := plan.Receipt()
			r.PhysicalBoardBound = true
			return r, nextError
		}
		var reply []byte
		var actionError error
		switch action.Kind {
		case gmsISPSet64:
			actionError = setFeature(binding.Handle, action.Payload[:])
		case gmsISPGet64:
			reply, actionError = getFeature(binding.Handle)
		case gmsISPWait:
			time.Sleep(time.Duration(action.WaitMS) * time.Millisecond)
		default:
			actionError = fmt.Errorf("invalid GMS host action")
		}
		if action.Block >= 0 {
			if action.Block%16 == 15 {
				markFlashPage(action.Block/16, 1)
			}
			if action.Block%8 == 0 || action.Block == 1023 {
				setProgress((action.Block + 1) * 100 / 1024)
			}
		}
		if err = plan.Accept(action.Token, reply, actionError); err != nil {
			r := plan.Receipt()
			r.PhysicalBoardBound = true
			return r, err
		}
	}
	r := plan.Receipt()
	r.PhysicalBoardBound = true
	return r, nil
}

func gmsOpenConfirmedUSER(user gmsUserCandidate) (uintptr, error) {
	h, err := openGMSUser(user.Info.Path)
	if err != nil {
		return 0, err
	}
	actual, err := gmsHandleIdentity(h)
	if err != nil || !possibleNewGMSUser(actual) {
		pCloseHandle.Call(h)
		return 0, fmt.Errorf("GMS USER collection changed before readback")
	}
	markers, err := gmsUSBMarkersOnHandle(h)
	if err != nil || !validGMSUSBMarkers(markers) || (user.Markers.SerialRead && user.Markers.Serial != "" && markers.Serial != user.Markers.Serial) {
		pCloseHandle.Call(h)
		return 0, fmt.Errorf("GMS USER GET identity changed before readback")
	}
	return h, nil
}

func gmsReadPass(h uintptr, sequence *uint16) ([]byte, error) {
	read := func(op byte, address uint32, count uint16) ([]byte, error) {
		*sequence++
		if *sequence == 0 {
			return nil, fmt.Errorf("GMS read sequence exhausted")
		}
		request, err := gmsUserReadPacket(op, address, count, *sequence)
		if err != nil {
			return nil, err
		}
		if err = setFeature(h, request[:]); err != nil {
			return nil, err
		}
		reply, err := getFeature(h)
		if err != nil {
			return nil, err
		}
		return validateGMSUserReadReply(request, reply)
	}
	if _, err := read(0, 0, 0); err != nil {
		return nil, err
	}
	result := make([]byte, 65536)
	for address := uint32(0); address < 65536; {
		if shouldStop() {
			return nil, fmt.Errorf("STOP during USER read; no byte verification declared")
		}
		count := uint16(48)
		if 65536-address < 48 {
			count = uint16(65536 - address)
		}
		data, err := read(1, address, count)
		if err != nil {
			return nil, err
		}
		copy(result[address:address+uint32(count)], data)
		address += uint32(count)
		if address%1024 < uint32(count) || address == 65536 {
			markFlashPage(int(address-1)/1024, 2)
		}
		setProgress(int(address) * 100 / 65536)
	}
	return result, nil
}

func gmsSingleRead(h uintptr) ([]byte, error) {
	sequence := uint16(0)
	setStatus("GMS: чтение прошивки")
	return gmsReadPass(h, &sequence)
}

func gmsLogResult(receipt gmsISPReceipt, failure error) {
	if failure != nil {
		appendLog(fmt.Sprintf("[GMS RESULT] sent=%d SUM16matched=%t error=%v\r\n", receipt.BytesAcceptedByHostAPI, receipt.SUM16Matched, failure))
		return
	}
	appendLog(fmt.Sprintf("[GMS SUM16 OK] bytes=%d expected=%04X actual=%04X; CMD07 accepted; no automatic USER readback.\r\n", receipt.BytesAcceptedByHostAPI, receipt.ExpectedSUM16, receipt.DeviceSUM16))
}

func gmsFlashWorker() {
	if err := allowSelectedImageWrite(); err != nil {
		setStatus(err.Error())
		return
	}
	uiMu.Lock()
	image := append([]byte(nil), selectedBytes...)
	path := selectedFirmware
	uiMu.Unlock()
	if message("MEDVED — прошивка GMS", "Прошить GMS выбранным образом?\r\n\r\n"+filepath.Base(path), MB_OKCANCEL|MB_ICONWARNING) != IDOK {
		return
	}
	setStatus("GMS: переход в режим прошивки")
	binding, err := gmsReadyBinding()
	if err != nil {
		setStatus("GMS: запись не началась: " + err.Error())
		appendLog("[GMS BIND FAIL] " + err.Error() + "\r\n")
		return
	}
	setStatus("GMS: запись — не отключайте устройство")
	receipt, err := gmsRunBoundPlan(binding, image)
	if err != nil {
		gmsLogResult(receipt, err)
		// Do not submit recovery commands into a possibly incomplete raw stream.
		gmsClearBinding()
		if receipt.BytesAcceptedByHostAPI == 0 && !receipt.ProgramOutcomeUnknown {
			setStatus("GMS: запись не началась: " + err.Error())
		} else {
			setStatus("GMS: запись остановлена: " + err.Error())
		}
		return
	}
	gmsLogResult(receipt, nil)
	gmsClearBinding()
	markAllFlashPages(5) // SUM16 confirmed; distinct from an explicit byte match.
	setProgress(100)
	setStatus("GMS: запись завершена, контрольная сумма совпала")
}

func gmsStandaloneReadWorker(verify bool, destination string) {
	user, err := gmsFindUniqueUser(true)
	if err != nil {
		setStatus("GMS READ: " + err.Error())
		return
	}
	uiMu.Lock()
	expected := append([]byte(nil), selectedBytes...)
	uiMu.Unlock()
	if verify {
		if err = validateGMSProgramImage(expected); err != nil {
			setStatus(err.Error())
			return
		}
	}
	h, err := gmsOpenConfirmedUSER(user)
	if err != nil {
		setStatus("GMS READ: " + err.Error())
		return
	}
	actual, err := gmsSingleRead(h)
	pCloseHandle.Call(h)
	if err != nil {
		setStatus("GMS READ: " + err.Error())
		return
	}
	if verify {
		if err = gmsConfirmByteVerification(expected, actual); err != nil {
			setStatus("GMS VERIFY: " + err.Error())
			return
		}
		markAllFlashPages(3)
		setStatus("GMS: все 65536 байт совпали с выбранным образом")
		appendLog(fmt.Sprintf("[GMS EXPLICIT VERIFY] one USER read; all bytes match; SHA256=%x\r\n", sha256.Sum256(actual)))
		return
	}
	if err = saveGMSBackup(destination, actual); err != nil {
		setStatus("GMS SAVE: " + err.Error())
		return
	}
	setStatus("GMS: резервная копия сохранена")
	appendLog(fmt.Sprintf("[GMS EXPLICIT BACKUP] %s SHA256=%x\r\n", destination, sha256.Sum256(actual)))
}
