//go:build windows

package main

import (
	"fmt"
	"syscall"
	"unicode/utf16"
	"unsafe"
)

func chooseSaveDestination(title, suggestedName, extension string) (string, bool, error) {
	buffer := make([]uint16, 32768)
	copy(buffer, utf16.Encode([]rune(suggestedName)))
	filter := utf16.Encode([]rune("Файл (*." + extension + ")\x00*." + extension + "\x00Все файлы\x00*.*\x00\x00"))
	const ofnOverwritePrompt = 0x00000002
	const ofnNoChangeDir = 0x00000008
	settings := OPENFILENAMEW{
		LStructSize: uint32(unsafe.Sizeof(OPENFILENAMEW{})), HwndOwner: hwndMain,
		LpstrFilter: &filter[0], NFilterIndex: 1, LpstrFile: &buffer[0], NMaxFile: uint32(len(buffer)),
		LpstrTitle: w(title), LpstrDefExt: w(extension),
		Flags: OFN_PATHMUSTEXIST | OFN_HIDEREADONLY | ofnOverwritePrompt | ofnNoChangeDir,
	}
	accepted, _, _ := comdlg32.NewProc("GetSaveFileNameW").Call(uintptr(unsafe.Pointer(&settings)))
	if accepted == 0 {
		failure, _, _ := comdlg32.NewProc("CommDlgExtendedError").Call()
		if failure != 0 {
			return "", false, fmt.Errorf("не удалось открыть выбор файла: %08X", uint32(failure))
		}
		return "", false, nil
	}
	return syscall.UTF16ToString(buffer), true, nil
}
