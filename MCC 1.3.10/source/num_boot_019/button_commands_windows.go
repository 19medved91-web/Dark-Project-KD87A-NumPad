//go:build windows

package main

// Native owner-drawn buttons send other notifications as well. Only the
// actual button's BN_CLICKED may invoke an operation.
func isButtonClickNotification(wparam, source, expected uintptr) bool {
	return (wparam>>16)&0xffff == 0 && source != 0 && expected != 0 && source == expected
}

func commandButtonHandle(id int) uintptr {
	switch id {
	case idTargetGAM:
		return hBtnTargetGAM
	case idTargetGMS:
		return hBtnTargetGMS
	case idSaveLog:
		return hBtnSaveLog
	case idClearLog:
		return hBtnClearLog
	case idDetect:
		return hBtnDetect
	case idBoot:
		return hBtnBoot
	case idBrowse:
		return hBtnBrowse
	case idFlash:
		return hBtnFlash
	case idClean:
		return hBtnClean
	case idRead:
		return hBtnRead
	case idVerify:
		return hBtnVerify
	case idStop:
		return hBtnStop
	}
	return 0
}
