//go:build windows

package main

import (
	"fmt"
)

func currentImageTarget() imageTarget {
	uiMu.Lock()
	defer uiMu.Unlock()
	return activeImageTarget
}

func beginOperation() bool {
	uiMu.Lock()
	if busy {
		uiMu.Unlock()
		return false
	}
	busy = true
	stopRequested = false
	programStarted = false
	uiMu.Unlock()
	setBusy(true)
	return true
}

func finishOperation() {
	uiMu.Lock()
	programStarted = false
	uiMu.Unlock()
	setBusy(false)
}

func selectImageTarget(target imageTarget) {
	if target != targetGAM && target != targetGMS {
		return
	}
	uiMu.Lock()
	if busy || activeImageTarget == target {
		uiMu.Unlock()
		return
	}
	activeImageTarget = target
	selectedImageTarget = ""
	selectedFirmware = ""
	selectedBytes = nil
	selectedChecksum = 0
	selectedSHA = ""
	uiMu.Unlock()
	gmsClearBinding()
	setNow(hFirmware, "Выберите "+string(target)+" .mdvd")
	setNow(hFwInfo, "IMAGE: —")
	setNow(hBtnTargetGAM, "GAM")
	setNow(hBtnTargetGMS, "GMS")
	if target == targetGMS {
		setNow(hBtnTargetGMS, "● GMS")
		setNow(hProfile, "GMS · обычный режим → режим прошивки · полная проверка после записи")
	} else {
		setNow(hBtnTargetGAM, "● GAM")
		setNow(hProfile, "GAM · обычный режим → режим прошивки")
	}
	setBusy(false)
	resetFlashMap()
	appendLog("[TARGET] " + string(target) + "; прежний выбор образа сброшен.\r\n")
	detect()
}

func allowSelectedImageWrite() error {
	uiMu.Lock()
	target, imageTarget, size := activeImageTarget, selectedImageTarget, len(selectedBytes)
	image := selectedBytes
	uiMu.Unlock()
	if target != imageTarget || size != 65536 {
		return fmt.Errorf("выберите образ для текущей модели нампада")
	}
	if target == targetGMS {
		return validateImageTarget(targetGMS, image)
	}
	if target != targetGAM {
		return fmt.Errorf("неизвестная модель нампада")
	}
	return nil
}

func eligibleGMSUser(x hidInfo) bool {
	return x.VID == 0x0c45 && x.PID == 0x8006 && x.UsagePage == 0xff13 && x.Usage == 1 && x.FeatureLength == 65
}

func detectGMS() {
	count, identified, ready := 0, 0, 0
	firstProblem := ""
	for _, x := range enumerateHID() {
		known := eligibleGMSUser(x)
		if known {
			count++
		}
		if possibleNewGMSUser(x) {
			marker, err := readGMSUSBMarkers(x)
			if err == nil && validGMSUSBMarkers(marker) {
				identified++
				known = true
			}
		}
		if !known {
			continue
		}
		if x.Location != "" && x.PhysicalInstance != "" && x.LocationError == "" {
			ready++
		} else if firstProblem == "" {
			firstProblem = x.LocationError
			if firstProblem == "" {
				firstProblem = "Windows не сообщила физический USB-порт"
			}
		}
	}
	total := count + identified
	if total > 0 && ready == 0 {
		set(hDevice, fmt.Sprintf("GMS найден: %d; USB-порт не определён", total))
		setStatus("GMS: устройство найдено, но USB-порт не определён")
		appendLog("[GMS PORT UNAVAILABLE] " + firstProblem + "\r\n")
		return
	}
	if identified > 0 {
		set(hDevice, fmt.Sprintf("GMS — обычный режим (МЕДВЕДЬ), найдено: %d", total))
	} else if count > 0 {
		set(hDevice, fmt.Sprintf("GMS — обычный режим (заводская прошивка), найдено: %d", total))
	} else {
		set(hDevice, "GMS в обычном режиме не найден")
	}
	setStatus("GMS: выберите образ GMS; запись запускается кнопкой FLASH")
}
