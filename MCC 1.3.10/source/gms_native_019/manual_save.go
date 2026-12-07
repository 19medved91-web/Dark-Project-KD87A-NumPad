package main

import (
	"fmt"
	"os"
	"path/filepath"
)

// A write is reachable only from an explicit Save As choice. This helper never
// invents a location, creates directories, or writes a companion file.
func saveExplicitFile(path string, data []byte) error {
	if path == "" || !filepath.IsAbs(path) {
		return fmt.Errorf("выберите полный путь сохранения")
	}
	file, err := os.OpenFile(path, os.O_WRONLY|os.O_CREATE|os.O_TRUNC, 0600)
	if err != nil {
		return err
	}
	n, err := file.Write(data)
	if err == nil && n != len(data) {
		err = fmt.Errorf("неполная запись файла")
	}
	if err == nil {
		err = file.Sync()
	}
	closeError := file.Close()
	if err == nil {
		err = closeError
	}
	return err
}
