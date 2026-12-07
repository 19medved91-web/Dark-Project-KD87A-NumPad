package main

import (
	"bytes"
	"crypto/sha256"
	"fmt"
)

type imageTarget string

const (
	targetGAM         imageTarget = "GAM"
	targetGMS         imageTarget = "GMS"
	gmsOriginalSHA256             = "cd1f07509723793ab2a1052ef26425454d19cb0add6b0676c980c42eb8b574ce"
	gms010SHA256                  = "efee4910de99aa430e09066c7a15a66ff60b8fbf57c6b268be7630e9965bfe28"
	// The reviewed canonical image has FF in both reserved profile pages, so
	// its normalized immutable-code digest is the same as its full digest.
	gms010CodeSHA256 = gms010SHA256
	gmsProfileStart  = 0xff40
	gmsProfileEnd    = 0xffc0
)

type embeddedImageIdentity struct {
	Target           imageTarget
	Version          string
	ProgramSupported bool
}

// Identification data is compiled into the EXE. A selected .mdvd is the only
// required input file. This is byte identification, never device identity.
func embeddedImage(hash string) (embeddedImageIdentity, bool) {
	switch hash {
	case gms010SHA256:
		return embeddedImageIdentity{targetGMS, "0.1.0", true}, true
	case gmsOriginalSHA256:
		return embeddedImageIdentity{targetGMS, "Dark Project original", false}, true
	default:
		return embeddedImageIdentity{}, false
	}
}

func identifyEmbeddedImage(image []byte) (embeddedImageIdentity, bool) {
	if identity, ok := embeddedImage(fmt.Sprintf("%x", sha256.Sum256(image))); ok {
		return identity, true
	}
	if len(image) != 65536 {
		return embeddedImageIdentity{}, false
	}
	// Only the two linker-reserved A/B data pages vary in a live backup.
	// Normalize a COPY solely for recognition: selected, written and verified
	// bytes and their full SHA remain exactly those of the user's file.
	normalized := append([]byte(nil), image...)
	for i := gmsProfileStart; i < gmsProfileEnd; i++ {
		normalized[i] = 0xff
	}
	if fmt.Sprintf("%x", sha256.Sum256(normalized)) == gms010CodeSHA256 {
		return embeddedImageIdentity{targetGMS, "0.1.0", true}, true
	}
	return embeddedImageIdentity{}, false
}

func hasGMSImageMarker(image []byte) bool {
	return bytes.Contains(bytes.ToUpper(image), []byte("MEDVED GMS")) ||
		bytes.Contains(image, []byte("MEDVED-GMS-0001")) ||
		bytes.Contains(image, []byte{'M', 0, 'E', 0, 'D', 0, 'V', 0, 'E', 0, 'D', 0, ' ', 0, 'G', 0, 'M', 0, 'S', 0})
}

func validateImageTarget(target imageTarget, image []byte) error {
	if target != targetGAM && target != targetGMS {
		return fmt.Errorf("неизвестная модель нампада")
	}
	identity, known := identifyEmbeddedImage(image)
	if target == targetGAM {
		if (known && identity.Target == targetGMS) || hasGMSImageMarker(image) {
			return fmt.Errorf("образ GMS нельзя загружать для GAM: выберите модель GMS")
		}
		return nil // Existing GAM file rules remain in validateFirmwareForTarget.
	}
	if len(image) != 65536 || !known || identity.Target != targetGMS {
		return fmt.Errorf("образ GMS не распознан или повреждён: контрольная сумма не совпала с поддерживаемой прошивкой")
	}
	if !identity.ProgramSupported {
		return fmt.Errorf("это заводская прошивка GMS; её восстановление этим флешером не поддерживается")
	}
	return validateGMSProgramImage(image)
}

// The original updater now independently establishes ROM family7040/00000320.
// A shared family profile is not board association. Legacy GAM methods stay
// unavailable for GMS; the GMS adapter has its own USER-to-ROM location gate.
func requireGMSWriteProfile() error {
	return fmt.Errorf("GMS: команды старого GAM backend здесь недоступны; используйте отдельный GMS путь с привязкой USER к ROM. Отдельный CLEAN для GMS не реализован")
}
