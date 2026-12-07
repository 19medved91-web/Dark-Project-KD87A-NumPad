//go:build windows

package main

import (
	"fmt"
	"strings"
)

// Match the original SONiX updater's USER open policy. Neither a sharing
// failure nor a missing access right is hidden behind a generic message.
// Identity and physical-port checks remain independent of the open policy.
func openGMSUser(path string) (uintptr, error) {
	var failures []string
	for _, access := range []uintptr{GENERIC_READ | GENERIC_WRITE, 0} {
		handle, err := openPathShare(path, access, FILE_SHARE_READ|FILE_SHARE_WRITE)
		if err == nil {
			return handle, nil
		}
		failures = append(failures, fmt.Sprintf("access=%08X: %v", access, err))
	}
	return 0, fmt.Errorf("не удалось открыть GMS: %s", strings.Join(failures, "; "))
}
