package main

import (
	"encoding/binary"
	"fmt"
	"regexp"
	"strings"
	"unicode/utf16"
)

var gmsLocationComponent = regexp.MustCompile(`^[A-Z0-9_]+\([A-Z0-9_.,+-]+\)$`)
var gmsUSBPortComponent = regexp.MustCompile(`^USB\([1-9A-F][0-9A-F]*\)$`)

// Location is the physical USB port route, not the VID/PID-dependent HID path.
// Reject missing/ambiguous topology instead of falling back to a broad7040.
func gmsNormalizeLocation(path string) (string, error) {
	p := strings.ToUpper(path)
	if p == "" || len(p) > 4096 || strings.TrimSpace(p) != p {
		return "", fmt.Errorf("invalid USB location path")
	}
	parts := strings.Split(p, "#")
	root, lastPort := -1, -1
	for i, component := range parts {
		if !gmsLocationComponent.MatchString(component) {
			return "", fmt.Errorf("invalid location component")
		}
		if strings.HasPrefix(component, "USBROOT(") {
			if root >= 0 {
				return "", fmt.Errorf("multiple USB roots")
			}
			root = i
		}
		if gmsUSBPortComponent.MatchString(component) {
			if root < 0 {
				return "", fmt.Errorf("USB port without root")
			}
			for _, previous := range parts[root+1 : i] {
				if !gmsUSBPortComponent.MatchString(previous) {
					return "", fmt.Errorf("interface before physical USB port")
				}
			}
			lastPort = i
		}
	}
	if root < 0 || lastPort <= root {
		return "", fmt.Errorf("physical USB port missing from location")
	}
	for _, component := range parts[lastPort+1:] {
		if !strings.HasPrefix(component, "USBMI(") && !strings.HasPrefix(component, "HID(") {
			return "", fmt.Errorf("unknown USB leaf suffix")
		}
	}
	return strings.Join(parts[:lastPort+1], "#"), nil
}

func gmsSingleLocation(paths []string) (string, error) {
	location := ""
	for _, path := range paths {
		normalized, err := gmsNormalizeLocation(path)
		if err != nil {
			// Windows may supply alternate ACPI/non-USB location strings for
			// the same already-identified physical USB node. They do not
			// invalidate a unique usable USB route from this same property.
			continue
		}
		if location != "" && normalized != location {
			return "", fmt.Errorf("multiple physical USB location paths")
		}
		location = normalized
	}
	if location == "" {
		return "", fmt.Errorf("USB location paths unavailable")
	}
	return location, nil
}

func gmsDecodeLocationMultiSZ(data []byte) ([]string, error) {
	if len(data) < 4 || len(data) > 32768 || len(data)%2 != 0 {
		return nil, fmt.Errorf("invalid location MULTI_SZ byte length")
	}
	u := make([]uint16, len(data)/2)
	for i := range u {
		u[i] = binary.LittleEndian.Uint16(data[2*i : 2*i+2])
	}
	if u[len(u)-1] != 0 || u[len(u)-2] != 0 {
		return nil, fmt.Errorf("unterminated location MULTI_SZ")
	}
	var out []string
	start := 0
	for i, c := range u {
		if c != 0 {
			continue
		}
		if i == start {
			for _, tail := range u[i:] {
				if tail != 0 {
					return nil, fmt.Errorf("data after MULTI_SZ terminator")
				}
			}
			break
		}
		out = append(out, string(utf16.Decode(u[start:i])))
		start = i + 1
	}
	if len(out) == 0 {
		return nil, fmt.Errorf("empty location MULTI_SZ")
	}
	return out, nil
}

func gmsPhysicalUSBInstance(instance string, vid, pid uint16) bool {
	u := strings.ToUpper(instance)
	parts := strings.SplitN(u, "\\", 3)
	if len(parts) != 3 || parts[0] != "USB" || strings.Contains(parts[1], "&MI_") {
		return false
	}
	prefix := fmt.Sprintf("VID_%04X&PID_%04X", vid, pid)
	return parts[1] == prefix || strings.HasPrefix(parts[1], prefix+"&REV_")
}

type gmsLocationCandidate struct{ Path, Location, PhysicalInstance string }

func gmsUniqueAtLocation(xs []gmsLocationCandidate, location string) (gmsLocationCandidate, error) {
	var result gmsLocationCandidate
	for _, x := range xs {
		if x.Location != location {
			continue
		}
		if result.Path != "" {
			return gmsLocationCandidate{}, fmt.Errorf("more than one matching vendor collection at the bound USB port")
		}
		if x.Path == "" || x.PhysicalInstance == "" {
			return gmsLocationCandidate{}, fmt.Errorf("incomplete bound device metadata")
		}
		result = x
	}
	if result.Path == "" {
		return result, fmt.Errorf("bound USB device not present")
	}
	return result, nil
}

// Separate from handle lifetime: closing/switching a GMS session must not turn
// the known GMS ROM into GAM. A fresh application has no bare-ROM grant.
type gmsPortModelRegistry struct{ owners map[string]imageTarget }

func (r *gmsPortModelRegistry) recordSuccessfulUSERBoot(target imageTarget, location string) error {
	if target != targetGAM && target != targetGMS {
		return fmt.Errorf("unknown bound model")
	}
	canonical, err := gmsNormalizeLocation(location)
	if err != nil || canonical != location {
		return fmt.Errorf("noncanonical USER physical location")
	}
	if r.owners == nil {
		r.owners = make(map[string]imageTarget)
	}
	r.owners[location] = target
	return nil
}
func (r *gmsPortModelRegistry) allowROM(target imageTarget, location string) error {
	if target != targetGAM && target != targetGMS {
		return fmt.Errorf("unknown bound model")
	}
	if location == "" || r.owners == nil || r.owners[location] != target {
		return fmt.Errorf("ROM model unbound or belongs to another model; return the intended device to normal USER mode first")
	}
	return nil
}
