//go:build windows

package main

import (
	"fmt"
	"strings"
)

// The original enum14 updater submits HFD and CMD01 through the same stored
// HID path without enumerating between them (4197A7 -> 4197C3, 420AA7/420C1F).
// This permits only the exact positively bound source path after HFD; it does
// not make arbitrary USER collections eligible for ISP commands.
func gmsSessionISPCandidate(binding *gmsSessionBinding, x hidInfo) (string, error) {
	if binding != nil && binding.DirectROM {
		source := binding.Source.Info
		if !gmsDirectCandidate(x) || !strings.EqualFold(x.Path, source.Path) ||
			x.PID != source.PID || x.Location != source.Location || x.PhysicalInstance != source.PhysicalInstance {
			return "", fmt.Errorf("direct GMS BOOT collection changed")
		}
		return "direct GMS BOOT", nil
	}
	if binding == nil || !binding.HFDSubmitted || binding.Source.Info.Path == "" || binding.Source.Info.Location == "" {
		return "", fmt.Errorf("no successful source USER HFD binding")
	}
	source := binding.Source.Info
	if !eligibleGMSUser(source) && !(possibleNewGMSUser(source) && validGMSUSBMarkers(binding.Source.Markers)) {
		return "", fmt.Errorf("source USER model was not positively identified as GMS")
	}
	if x.VID != 0x0c45 || x.FeatureLength != 65 {
		return "", fmt.Errorf("expected VID0C45/Feature65")
	}
	if x.LocationError != "" || x.Location == "" || x.PhysicalInstance == "" {
		return "", fmt.Errorf("physical USB metadata unavailable: %s", x.LocationError)
	}
	if x.Location != binding.Source.Info.Location {
		return "", fmt.Errorf("different USB port; expected %s", binding.Source.Info.Location)
	}
	if x.PID == 0x7040 {
		return "ROM 0C45:7040", nil
	}
	if x.Path != source.Path || x.PhysicalInstance != source.PhysicalInstance || x.VID != source.VID || x.PID != source.PID ||
		x.UsagePage != 0xff13 || x.Usage != 1 {
		return "", fmt.Errorf("not the exact bound source USER vendor collection")
	}
	if eligibleGMSUser(source) {
		return "in-place ISP on bound 0C45:8006 USER path", nil
	}
	if possibleNewGMSUser(source) && validGMSUSBMarkers(binding.Source.Markers) {
		return "in-place ISP on bound GMS 0C45:8007 USER path", nil
	}
	return "", fmt.Errorf("source USER model was not positively identified as GMS")
}

func gmsValidateHeldISPIdentity(binding *gmsSessionBinding, candidate, actual hidInfo) error {
	if _, err := gmsSessionISPCandidate(binding, candidate); err != nil {
		return err
	}
	if actual.VID != candidate.VID || actual.PID != candidate.PID || actual.FeatureLength != 65 ||
		actual.UsagePage != candidate.UsagePage || actual.Usage != candidate.Usage {
		return fmt.Errorf("held ISP attributes changed: %04X:%04X usage=%04X:%04X Feature=%d", actual.VID, actual.PID, actual.UsagePage, actual.Usage, actual.FeatureLength)
	}
	return nil
}

func gmsISPDescription(x hidInfo) string {
	return fmt.Sprintf("%04X:%04X usage=%04X:%04X Feature=%d location=%s physical=%s", x.VID, x.PID, x.UsagePage, x.Usage, x.FeatureLength, x.Location, x.PhysicalInstance)
}

// One discovery result is kept in RAM and shown only if the existing wait
// fails. Bound the number and length of distinct reasons; never log per poll.
type gmsBindingFailures struct {
	items []string
	extra int
}

func (f *gmsBindingFailures) Add(reason string) {
	if len(reason) > 768 {
		reason = reason[:768] + "..."
	}
	for _, previous := range f.items {
		if previous == reason {
			return
		}
	}
	if len(f.items) < 8 {
		f.items = append(f.items, reason)
	} else {
		f.extra++
	}
}

func (f *gmsBindingFailures) String() string {
	if len(f.items) == 0 {
		return "neither ROM7040 nor the bound source USER path was enumerated"
	}
	result := strings.Join(f.items, "; ")
	if f.extra != 0 {
		result += fmt.Sprintf("; %d additional rejected collections", f.extra)
	}
	return result
}
