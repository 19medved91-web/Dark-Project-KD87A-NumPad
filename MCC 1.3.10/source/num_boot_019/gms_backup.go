package main

import "fmt"

// Called only after an explicit BACKUP/READ action and user Save As selection.
func saveGMSBackup(path string, image []byte) error {
	if len(image) != 65536 {
		return fmt.Errorf("GMS backup requires 65536 bytes")
	}
	return saveExplicitFile(path, image)
}
