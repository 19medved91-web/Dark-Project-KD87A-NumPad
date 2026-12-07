//go:build windows

package main

import (
	"encoding/hex"
	"encoding/json"
	"fmt"
	"os"
	"unsafe"
)

// Presentation/process adapter only. The GAM BOOT implementation is retained
// from 0.19; this entry cannot select an image or invoke a flash/clean worker.
type nativeBoot019Result struct {
	OK           bool   `json:"ok"`
	Error        string `json:"error"`
	Path         string `json:"path"`
	Product      uint16 `json:"product"`
	Revision     uint16 `json:"revision"`
	UsagePage    uint16 `json:"usagePage"`
	Usage        uint16 `json:"usage"`
	FeatureBytes uint16 `json:"featureBytes"`
	Version      string `json:"version"`
}

// Read metadata from the handle that openBoot has just validated with CMD01.
// No new Feature request or second path open is added here.
func nativeBoot019Metadata(h uintptr, path string, version []byte) (nativeBoot019Result, error) {
	result := nativeBoot019Result{Path: path, Version: hex.EncodeToString(version)}
	var attributes HIDDAttributes
	attributes.Size = uint32(unsafe.Sizeof(attributes))
	ok, _, failure := pHidDGetAttributes.Call(h, uintptr(unsafe.Pointer(&attributes)))
	if ok == 0 {
		return result, fmt.Errorf("confirmed BOOT metadata attributes: %v", failure)
	}
	result.Product, result.Revision = attributes.ProductID, attributes.VersionNumber
	var data uintptr
	ok, _, failure = hid.NewProc("HidD_GetPreparsedData").Call(h, uintptr(unsafe.Pointer(&data)))
	if ok == 0 {
		return result, fmt.Errorf("confirmed BOOT metadata preparsed data: %v", failure)
	}
	defer hid.NewProc("HidD_FreePreparsedData").Call(data)
	var caps [32]uint16
	status, _, _ := hid.NewProc("HidP_GetCaps").Call(data, uintptr(unsafe.Pointer(&caps[0])))
	if uint32(status) != 0x00110000 {
		return result, fmt.Errorf("confirmed BOOT metadata caps: status 0x%08X", uint32(status))
	}
	result.UsagePage, result.Usage, result.FeatureBytes = caps[1], caps[0], caps[4]
	return result, nil
}

func nativeBoot019Run() nativeBoot019Result {
	uiMu.Lock()
	activeImageTarget = targetGAM
	stopRequested = false
	uiMu.Unlock()
	resetNUMProbeLog()
	if err := enterBoot(); err != nil {
		return nativeBoot019Result{Error: err.Error()}
	}
	// Exactly the fresh validation/close sequence used after enterBoot by
	// original bootWorker. Do not substitute an earlier cached CMD01 result.
	h, path, version, err := openBoot()
	if err != nil {
		return nativeBoot019Result{Error: err.Error()}
	}
	defer pCloseHandle.Call(h)
	result, err := nativeBoot019Metadata(h, path, version)
	if err != nil {
		result.Error = err.Error()
		return result
	}
	result.OK = true
	return result
}

func nativeBoot019Main() {
	result := nativeBoot019Result{}
	if len(os.Args) != 1 {
		result.Error = "This BOOT-only entry takes no arguments."
	} else {
		result = nativeBoot019Run()
	}
	// Run has returned and closed its validated handle before publishing.
	if err := json.NewEncoder(os.Stdout).Encode(result); err != nil {
		fmt.Fprintln(os.Stderr, err)
		os.Exit(1)
	}
	if !result.OK {
		uiMu.Lock()
		log := logText
		uiMu.Unlock()
		if log != "" {
			fmt.Fprint(os.Stderr, log)
		}
		os.Exit(1)
	}
}
