package main

import "strings"

type gmsUSBMarkers struct {
	Index4     string
	Serial     string
	Index4Read bool
	SerialRead bool
}

// These strings are retrieved by standard USB string GET operations. No
// vendor SET packet is sent to discover the board model. The new GMS image's
// immutable descriptor4 provides identity even when UID/serial is unavailable.
func validGMSUSBMarkers(m gmsUSBMarkers) bool {
	if m.Index4Read && m.Index4 == "MEDVED GMS 0.1.0" {
		return true
	}
	if !m.SerialRead || len(m.Serial) != 20 || !strings.HasPrefix(m.Serial, "GMS-") {
		return false
	}
	for _, c := range m.Serial[4:] {
		if !(c >= '0' && c <= '9' || c >= 'A' && c <= 'F') {
			return false
		}
	}
	return true
}

func hasGMSUSBMarker(m gmsUSBMarkers) bool {
	// A changed GMS version or malformed GMS-tagged serial must not silently
	// fall back into the older GAM route.
	return m.Index4Read && strings.HasPrefix(m.Index4, "MEDVED GMS") ||
		m.SerialRead && strings.HasPrefix(m.Serial, "GMS-")
}

func validApprovedGAMUSBMarkers(m gmsUSBMarkers) bool {
	if hasGMSUSBMarker(m) || !m.SerialRead || len(m.Serial) != 16 {
		return false
	}
	for _, c := range m.Serial {
		if !(c >= '0' && c <= '9' || c >= 'A' && c <= 'F') {
			return false
		}
	}
	return true
}
