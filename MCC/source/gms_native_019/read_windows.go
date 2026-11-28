//go:build windows

package main

import (
	"crypto/sha256"
	"encoding/binary"
	"fmt"
)

func userReadRequest(h uintptr, op byte, address uint32, count uint16, seq uint16) ([]byte, error) {
	p := make([]byte, 64)
	p[0] = 4
	p[1] = 0x7d
	p[2] = op
	p[3] = 1
	copy(p[4:8], "MVR2")
	binary.LittleEndian.PutUint32(p[8:12], address)
	binary.LittleEndian.PutUint16(p[12:14], count)
	binary.LittleEndian.PutUint16(p[14:16], seq)
	if e := setFeature(h, p); e != nil {
		return nil, e
	}
	q, e := getFeature(h)
	if e != nil {
		return nil, e
	}
	if len(q) != 64 || q[0] != 4 || q[1] != 0x7d || q[2] != op || q[3] != 1 || string(q[4:8]) != "MVD2" || binary.LittleEndian.Uint16(q[14:16]) != seq {
		return nil, fmt.Errorf("MVD2 read unsupported or wrong reply; no BOOT, erase, program, or reader installation attempted")
	}
	if op == 0 {
		if binary.LittleEndian.Uint32(q[8:12]) != 65536 || binary.LittleEndian.Uint16(q[12:14]) != 48 ||
			binary.LittleEndian.Uint32(q[16:20]) != 1 || binary.LittleEndian.Uint32(q[20:24]) != 1 ||
			binary.LittleEndian.Uint32(q[24:28]) != 0 || binary.LittleEndian.Uint32(q[28:32]) != 65536 {
			return nil, fmt.Errorf("MVD2 target/geometry mismatch: expected NUM 64 KiB USER")
		}
	} else if q[13] != 0 || binary.LittleEndian.Uint32(q[8:12]) != address || q[12] != byte(count) {
		return nil, fmt.Errorf("MVD2 read address/count/status mismatch at 0x%04X", address)
	}
	return q, nil
}
func readNUMPass(h uintptr, seq *uint16, pass int) ([]byte, error) {
	*seq++
	if _, e := userReadRequest(h, 0, 0, 0, *seq); e != nil {
		return nil, e
	}
	image := make([]byte, 65536)
	for address := uint32(0); address < 65536; {
		if shouldStop() {
			return nil, fmt.Errorf("STOP; runtime firmware unchanged")
		}
		count := uint16(48)
		if 65536-address < 48 {
			count = uint16(65536 - address)
		}
		*seq++
		p, e := userReadRequest(h, 1, address, count, *seq)
		if e != nil {
			return nil, e
		}
		copy(image[address:address+uint32(count)], p[16:16+int(count)])
		address += uint32(count)
		if address%1024 < uint32(count) || address == 65536 {
			markFlashPage(int(address-1)/1024, 2)
		}
		setProgress(int(address) * 100 / 65536)
	}
	return image, nil
}
func readWorker(verify bool, destination string) {
	defer finishOperation()
	if currentImageTarget() == targetGMS {
		gmsStandaloneReadWorker(verify, destination)
		return
	}
	if currentImageTarget() != targetGAM {
		setStatus(requireGMSWriteProfile().Error())
		return
	}
	setBusy(true)
	resetFlashMap()
	uiMu.Lock()
	expected := append([]byte(nil), selectedBytes...)
	uiMu.Unlock()
	if verify && len(expected) != 65536 {
		setStatus("SELECT NUM .MDVD BEFORE BYTE VERIFY")
		return
	}
	target, _, e := resolveHFDTarget()
	if e != nil {
		setStatus("READ FAILED: " + e.Error())
		return
	}
	if e = rejectGMSUserForGAM(target); e != nil {
		setStatus("READ BLOCKED: " + e.Error())
		return
	}
	h, e := openRW(target.Path)
	if e != nil {
		setStatus("READ FAILED: " + e.Error())
		return
	}
	defer pCloseHandle.Call(h)
	setStatus("Чтение текущей прошивки NUM")
	seq := uint16(0)
	first, e := readNUMPass(h, &seq, 1)
	if e != nil {
		setStatus("READ FAILED: " + e.Error())
		appendLog("[READ] " + e.Error() + "\r\n")
		return
	}
	digest := fmt.Sprintf("%x", sha256.Sum256(first))
	if verify {
		count, firstMismatch := 0, -1
		for i := range first {
			if first[i] != expected[i] {
				count++
				if firstMismatch < 0 {
					firstMismatch = i
				}
			}
		}
		if count != 0 {
			setStatus(fmt.Sprintf("BYTE VERIFY FAIL: %d differences, first 0x%04X", count, firstMismatch))
			appendLog(fmt.Sprintf("[BYTE VERIFY FAIL] differences=%d first=0x%04X expected=%02X actual=%02X actualSHA256=%s\r\n", count, firstMismatch, expected[firstMismatch], first[firstMismatch], digest))
			return
		}
		markAllFlashPages(3)
		setStatus("BYTE VERIFIED — ALL 65536 BYTES MATCH")
		appendLog("[BYTE VERIFIED] one explicit read; all 65536 bytes match selected .mdvd; SHA256=" + digest + "\r\n")
		return
	}
	if e = saveExplicitFile(destination, first); e != nil {
		setStatus("SAVE FAILED: " + e.Error())
		return
	}
	setStatus("Резервная копия сохранена")
	appendLog("[READ SAVED] " + destination + " SHA256=" + digest + "; one explicit USER read.\r\n")

}
func startRead(verify bool) {
	if !beginOperation() {
		return
	}
	destination := ""
	if !verify {
		path, selected, err := chooseSaveDestination("Сохранить резервную копию", "MEDVED_"+string(currentImageTarget())+"_READ.mdvd", "mdvd")
		if err != nil {
			finishOperation()
			setStatus("Сохранение отменено: " + err.Error())
			return
		}
		if !selected {
			finishOperation()
			return
		}
		destination = path
	}
	go readWorker(verify, destination)
}
