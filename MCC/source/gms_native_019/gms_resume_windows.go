//go:build windows

package main

import (
	"bytes"
	"fmt"
	"strings"
)

func gmsDirectCandidate(x hidInfo) bool {
	return x.Path != "" && x.Location != "" && x.PhysicalInstance != "" && x.LocationError == "" &&
		(eligibleGMSUser(x) || x.VID == targetVID && x.PID == bootPID && x.FeatureLength == wireSize)
}

func gmsValidateIdleReply(reply []byte) error {
	if err := gmsValidateROMVersion(reply); err != nil {
		return err
	}
	if !bytes.Equal(reply[4:8], []byte{0xfa, 0xfa, 0xfa, 0xfa}) {
		return fmt.Errorf("GMS ROM: CMD01 ACK is absent")
	}
	return nil
}

func gmsStartupReply(reply []byte) bool {
	if len(reply) != gmsISPPayloadBytes {
		return false
	}
	var zero [16]byte
	// ROM initializes the first 16 payload bytes; unused report tail is not part of the state.
	return bytes.Equal(reply[:16], zero[:])
}

func gmsFindDirectROM(path string) (hidInfo, error) {
	var candidate hidInfo
	count := 0
	for _, x := range enumerateHID() {
		if !(eligibleGMSUser(x) || possibleNewGMSUser(x) ||
			x.VID == targetVID && x.PID == bootPID && x.FeatureLength >= wireSize) {
			continue
		}
		count++
		if strings.EqualFold(x.Path, path) && gmsDirectCandidate(x) {
			candidate = x
		}
	}
	if count != 1 || candidate.Path == "" {
		return hidInfo{}, fmt.Errorf("leave one NumPad connected and select its GMS BOOT collection")
	}
	return candidate, nil
}

func gmsResumeROM(path string) (*gmsSessionBinding, error) {
	if path == "" || gmsBindingSnapshot() != nil {
		return nil, fmt.Errorf("direct GMS BOOT requires a new session and one selected path")
	}
	candidate, err := gmsFindDirectROM(path)
	if err != nil {
		return nil, err
	}
	if shouldStop() {
		return nil, fmt.Errorf("STOP before GMS BOOT confirmation")
	}
	handle, err := openGMSUser(candidate.Path)
	if err != nil {
		return nil, err
	}
	keep := false
	defer func() {
		if !keep {
			pCloseHandle.Call(handle)
		}
	}()

	binding := &gmsSessionBinding{Source: gmsUserCandidate{Info: candidate}, DirectROM: true, ROM: candidate, Handle: handle}
	actual, err := gmsHandleIdentity(handle)
	if err != nil {
		return nil, err
	}
	if err = gmsValidateHeldISPIdentity(binding, candidate, actual); err != nil {
		return nil, err
	}
	initial, err := getFeature(handle)
	if err != nil {
		return nil, fmt.Errorf("GMS BOOT GET: %w", err)
	}
	startup := candidate.PID == bootPID && gmsStartupReply(initial)
	if !startup {
		if err = gmsValidateIdleReply(initial); err != nil {
			return nil, fmt.Errorf("GMS idle BOOT not confirmed; reconnect if a write was interrupted: %w", err)
		}
	}
	if shouldStop() {
		return nil, fmt.Errorf("STOP before GMS CMD01")
	}
	reply, err := gmsProbeROMHandle(binding, candidate, handle)
	if err != nil {
		return nil, err
	}
	if !startup && !bytes.Equal(initial[12:16], reply[12:16]) {
		return nil, fmt.Errorf("GMS ROM options changed during confirmation")
	}
	binding.ROMPreflight = append([]byte(nil), reply...)
	gmsStoreBinding(binding)
	keep = true
	return binding, nil
}
