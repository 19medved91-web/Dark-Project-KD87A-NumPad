//go:build windows

package main

import (
	"fmt"
	"syscall"
	"unsafe"
)

var gmsKnownPortModels gmsPortModelRegistry

func recordSuccessfulUSERBoot(target imageTarget, location string) error {
	uiMu.Lock()
	defer uiMu.Unlock()
	return gmsKnownPortModels.recordSuccessfulUSERBoot(target, location)
}
func allowBoundROMModel(target imageTarget, x hidInfo) error {
	if x.LocationError != "" || x.PhysicalInstance == "" {
		return fmt.Errorf("ROM physical metadata unavailable")
	}
	uiMu.Lock()
	defer uiMu.Unlock()
	return gmsKnownPortModels.allowROM(target, x.Location)
}

func possibleNewGMSUser(x hidInfo) bool {
	return x.VID == 0x0c45 && x.PID == 0x8007 && x.UsagePage == 0xff13 && x.Usage == 1 && x.FeatureLength == 65
}

func readGMSUSBMarkers(x hidInfo) (gmsUSBMarkers, error) {
	var m gmsUSBMarkers
	if x.VID != 0x0c45 || x.PID != 0x8007 {
		return m, fmt.Errorf("not a shared 8007 USER target")
	}
	h, err := openPath(x.Path, 0)
	if err != nil {
		return m, err
	}
	defer pCloseHandle.Call(h)
	return gmsUSBMarkersOnHandle(h)
}

func gmsUSBMarkersOnHandle(h uintptr) (gmsUSBMarkers, error) {
	var m gmsUSBMarkers
	var indexed, serial [128]uint16
	ok, _, _ := hid.NewProc("HidD_GetIndexedString").Call(h, 4, uintptr(unsafe.Pointer(&indexed[0])), uintptr(len(indexed)*2))
	m.Index4Read = ok != 0
	if m.Index4Read {
		m.Index4 = syscall.UTF16ToString(indexed[:])
	}
	ok, _, _ = hid.NewProc("HidD_GetSerialNumberString").Call(h, uintptr(unsafe.Pointer(&serial[0])), uintptr(len(serial)*2))
	m.SerialRead = ok != 0
	if m.SerialRead {
		m.Serial = syscall.UTF16ToString(serial[:])
	}
	if !m.Index4Read && !m.SerialRead {
		return m, fmt.Errorf("USER target USB identity strings unavailable")
	}
	return m, nil
}

func rejectGMSUserForGAM(x hidInfo) error {
	if currentImageTarget() != targetGAM || x.VID != 0x0c45 || x.PID != 0x8007 {
		return nil
	}
	m, err := readGMSUSBMarkers(x)
	if err != nil {
		return fmt.Errorf("GAM/GMS USER identity unresolved; no BOOT/write: %w", err)
	}
	if hasGMSUSBMarker(m) {
		if x.Location != "" {
			_ = recordSuccessfulUSERBoot(targetGMS, x.Location)
		}
		return fmt.Errorf("this USER device identifies as GMS; select GMS, not GAM")
	}
	if !validApprovedGAMUSBMarkers(m) || x.Location == "" || x.PhysicalInstance == "" || x.LocationError != "" {
		return fmt.Errorf("approved GAM USER identity/physical port not established; no BOOT/read/write")
	}
	return nil
}

// Reserved for an already positively identified new GMS image. This is never
// called as an exploratory vendor SET probe against stock/GAM/unknown USER.
func readConfirmedGMSUserCapabilities(x hidInfo) error {
	if currentImageTarget() != targetGMS {
		return fmt.Errorf("GMS mode required before GMS capability request")
	}
	if !possibleNewGMSUser(x) {
		return fmt.Errorf("not a GMS USER vendor collection")
	}
	m, err := readGMSUSBMarkers(x)
	if err != nil || !validGMSUSBMarkers(m) {
		return fmt.Errorf("positive GMS USB string identity required")
	}
	h, err := openRW(x.Path)
	if err != nil {
		return err
	}
	defer pCloseHandle.Call(h)
	return gmsCapabilitiesOnHandle(h)
}

func gmsCapabilitiesOnHandle(h uintptr) error {
	m, err := gmsUSBMarkersOnHandle(h)
	if err != nil || !validGMSUSBMarkers(m) {
		return fmt.Errorf("positive GMS USB GET marker required before vendor request")
	}
	p := gmsUserIdentityRequest()
	if err = setFeature(h, p[:]); err != nil {
		return err
	}
	reply, err := getFeature(h)
	if err != nil {
		return err
	}
	return validateGMSUserIdentity(reply)
}
