//go:build windows

package main

import (
	"runtime"
	"syscall"
	"unsafe"
)

// Same dark-blue palette, sidebar, bordered panels, card map and native controls
// as KD KFLASHER. Each product keeps its own ROM protocol and embedded icon.
type numPaint struct {
	DC              uintptr
	Erase           int32
	Rect            RECT
	Restore, Update int32
	Reserved        [32]byte
}

var numMapRect = RECT{320, 170, 1330, 446}

func fillNUM(dc uintptr, r RECT, brush uintptr) {
	pFillRect.Call(dc, uintptr(unsafe.Pointer(&r)), brush)
}
func panelNUM(dc uintptr, r RECT) {
	fillNUM(dc, r, brPanel)
	pFrameRect.Call(dc, uintptr(unsafe.Pointer(&r)), brBorder)
}
func paintNUMWindow(hwnd uintptr) {
	var ps numPaint
	dc, _, _ := user32.NewProc("BeginPaint").Call(hwnd, uintptr(unsafe.Pointer(&ps)))
	defer user32.NewProc("EndPaint").Call(hwnd, uintptr(unsafe.Pointer(&ps)))
	for _, r := range []RECT{{10, 10, 310, 160}, {10, 170, 310, 780}, {320, 10, 1330, 160}, numMapRect, {320, 456, 1330, 780}} {
		panelNUM(dc, r)
	}
	inst, _, _ := pGetModuleHandleW.Call(0)
	icon, _, _ := user32.NewProc("LoadImageW").Call(inst, 1, 1, 80, 80, 0)
	if icon != 0 {
		user32.NewProc("DrawIconEx").Call(dc, 26, 34, icon, 80, 80, 0, 0, 3)
		user32.NewProc("DestroyIcon").Call(icon)
	}
	uiMu.Lock()
	states := pageStates
	uiMu.Unlock()
	colors := []uintptr{color(170, 182, 193), color(255, 149, 24), color(110, 160, 195), color(79, 198, 106), color(240, 68, 68), color(81, 169, 208)}
	brushes := make([]uintptr, len(colors))
	for i, c := range colors {
		brushes[i], _, _ = pCreateSolidBrush.Call(c)
		defer pDeleteObject.Call(brushes[i])
	}
	for i, state := range states {
		x, y := int32(366+(i%16)*57), int32(232+(i/16)*36)
		if int(state) >= len(brushes) {
			state = 0
		}
		fillNUM(dc, RECT{x, y, x + 48, y + 25}, brushes[state])
	}
}
func invalidateNUMMap() {
	uiPost(func() { pInvalidateRect.Call(hwndMain, uintptr(unsafe.Pointer(&numMapRect)), 0) })
}
func resetFlashMap() { uiMu.Lock(); pageStates = [64]byte{}; uiMu.Unlock(); invalidateNUMMap() }
func markFlashPage(page int, state byte) {
	if page < 0 || page >= 64 {
		return
	}
	uiMu.Lock()
	pageStates[page] = state
	uiMu.Unlock()
	invalidateNUMMap()
}
func markAllFlashPages(state byte) {
	uiMu.Lock()
	for i := range pageStates {
		pageStates[i] = state
	}
	uiMu.Unlock()
	invalidateNUMMap()
}
func saveNUMLog() {
	uiMu.Lock()
	snapshot := logText
	uiMu.Unlock()
	path, selected, err := chooseSaveDestination("Сохранить журнал", "MEDVED_NUM_FLASHER_0.19.log", "log")
	if err != nil {
		message("SAVE LOG", err.Error(), MB_OK|MB_ICONERROR)
		return
	}
	if !selected {
		return
	}
	if err = saveExplicitFile(path, []byte(snapshot)); err != nil {
		message("SAVE LOG", err.Error(), MB_OK|MB_ICONERROR)
		return
	}
	setStatus("Журнал сохранён")
}

func applyNUMDarkCaption(hwnd uintptr) {
	p := syscall.NewLazyDLL("dwmapi.dll").NewProc("DwmSetWindowAttribute")
	if p.Find() != nil {
		return
	}
	on := int32(1)
	p.Call(hwnd, 20, uintptr(unsafe.Pointer(&on)), 4)
	p.Call(hwnd, 19, uintptr(unsafe.Pointer(&on)), 4)
	black := uint32(0)
	text := uint32(0x00f3ede7)
	p.Call(hwnd, 35, uintptr(unsafe.Pointer(&black)), 4) // DWMWA_CAPTION_COLOR
	p.Call(hwnd, 36, uintptr(unsafe.Pointer(&text)), 4)  // DWMWA_TEXT_COLOR
}
func runStyledNUM() {
	runtime.LockOSThread()
	defer runtime.UnlockOSThread()
	brBlack, _, _ = pCreateSolidBrush.Call(color(11, 18, 26))
	brPanel, _, _ = pCreateSolidBrush.Call(color(16, 27, 39))
	brButton, _, _ = pCreateSolidBrush.Call(color(19, 33, 48))
	brButtonPressed, _, _ = pCreateSolidBrush.Call(color(38, 58, 75))
	brBorder, _, _ = pCreateSolidBrush.Call(color(38, 58, 75))
	brProgress, _, _ = pCreateSolidBrush.Call(color(31, 182, 213))
	hFont, _, _ = pCreateFontW.Call(signed32(-17), 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, uintptr(unsafe.Pointer(w("Segoe UI"))))
	hTitleFont, _, _ = pCreateFontW.Call(signed32(-23), 0, 0, 0, 700, 0, 0, 0, 1, 0, 0, 5, 0, uintptr(unsafe.Pointer(w("Segoe UI"))))
	inst, _, _ := pGetModuleHandleW.Call(0)
	icon, _, _ := user32.NewProc("LoadIconW").Call(inst, 1)
	cls := w("MEDVED_NUM_FLASHER_015")
	wc := WNDCLASS{WndProc: syscall.NewCallback(wndProc), Instance: inst, Icon: icon, Background: brBlack, ClassName: cls}
	if a, _, _ := pRegisterClassW.Call(uintptr(unsafe.Pointer(&wc))); a == 0 {
		return
	}
	hwndMain, _, _ = pCreateWindowExW.Call(0, uintptr(unsafe.Pointer(cls)), uintptr(unsafe.Pointer(w("MEDVED NUM FLASHER 0.19 — GAM / GMS"))), WS_OVERLAPPED|WS_CAPTION|WS_SYSMENU|WS_MINIMIZEBOX|WS_CLIPCHILDREN, CW_USEDEFAULT, CW_USEDEFAULT, 1358, 862, 0, 0, inst, 0)
	if hwndMain == 0 {
		return
	}
	applyNUMDarkCaption(hwndMain)
	label(hwndMain, "MEDVED", 120, 41, 170, 34, true)
	label(hwndMain, "NUM FLASHER 0.19", 120, 88, 175, 27, false)
	label(hwndMain, "Operations", 26, 183, 220, 30, true)
	label(hwndMain, "FIRMWARE", 26, 222, 265, 22, false)
	hFirmware = panelStatic(hwndMain, "Выберите GAM .mdvd", 26, 247, 266, 48)
	hBtnBrowse = button(hwndMain, "ВЫБРАТЬ .MDVD", idBrowse, 26, 305, 266, 34)
	hBtnBoot = button(hwndMain, "Режим прошивки", idBoot, 26, 350, 266, 38)
	hBtnFlash = button(hwndMain, "FLASH NUMPAD", idFlash, 26, 396, 266, 38)
	hBtnClean = button(hwndMain, "FULL CLEAN USER", idClean, 26, 442, 266, 38)
	hBtnRead = button(hwndMain, "BACKUP / READ", idRead, 26, 488, 266, 38)
	hBtnVerify = button(hwndMain, "BYTE VERIFY", idVerify, 26, 534, 266, 38)
	hBtnSaveLog = button(hwndMain, "SAVE LOG", idSaveLog, 26, 580, 266, 38)
	hBtnStop = button(hwndMain, "STOP", idStop, 26, 626, 266, 38)
	label(hwndMain, "ISP PASSWORD · HEX BYTES", 26, 683, 266, 22, false)
	hISPPassword, _, _ = pCreateWindowExW.Call(0, uintptr(unsafe.Pointer(w("EDIT"))), uintptr(unsafe.Pointer(w("12345678"))), WS_CHILD|WS_VISIBLE|WS_BORDER|0x20, 26, 711, 266, 31, hwndMain, 0, inst, 0)
	pSendMessageW.Call(hISPPassword, WM_SETFONT, hFont, 1)
	label(hwndMain, "Device", 338, 20, 210, 30, true)
	hDevice = panelStatic(hwndMain, "NOT CHECKED", 338, 56, 640, 28)
	hBtnTargetGAM = button(hwndMain, "● GAM", idTargetGAM, 990, 56, 150, 28)
	hBtnTargetGMS = button(hwndMain, "GMS", idTargetGMS, 1150, 56, 160, 28)
	hProfile = label(hwndMain, "GAM · SN32F24xB · USER 0C45:8007 · BOOT 0C45:7040 · CS0", 338, 89, 965, 24, false)
	hFwInfo = label(hwndMain, "IMAGE: —", 338, 121, 965, 25, false)
	hBtnDetect = button(hwndMain, "Refresh", idDetect, 1170, 23, 140, 34)
	label(hwndMain, "USER FLASH MAP (64 × 1 KiB = 64 KiB)", 338, 184, 700, 30, true)
	label(hwndMain, "Range: 0x0000 … 0xFFFF", 1015, 190, 295, 24, false)
	label(hwndMain, "000", 332, 233, 32, 25, false)
	label(hwndMain, "016", 332, 269, 32, 25, false)
	label(hwndMain, "032", 332, 305, 32, 25, false)
	label(hwndMain, "048", 332, 341, 32, 25, false)
	label(hwndMain, "ORANGE: sent   CYAN: SUM16 match   BLUE: read   GREEN: manual byte match   RED: error", 338, 392, 965, 24, false)
	label(hwndMain, "FLASH: запись и SUM16. Побайтовая проверка запускается только отдельной кнопкой.", 338, 417, 965, 22, false)
	label(hwndMain, "Log", 338, 467, 120, 30, true)
	hBtnClearLog = button(hwndMain, "Clear Log", idClearLog, 1170, 467, 140, 30)
	hLog, _, _ = pCreateWindowExW.Call(0, uintptr(unsafe.Pointer(w("EDIT"))), uintptr(unsafe.Pointer(w(""))), WS_CHILD|WS_VISIBLE|WS_BORDER|WS_VSCROLL|ES_MULTILINE|ES_AUTOVSCROLL|ES_READONLY, 338, 507, 972, 205, hwndMain, 0, inst, 0)
	pSendMessageW.Call(hLog, WM_SETFONT, hFont, 1)
	hProgress, _, _ = pCreateWindowExW.Call(0, uintptr(unsafe.Pointer(w("STATIC"))), 0, WS_CHILD|WS_VISIBLE|SS_OWNERDRAW, 338, 727, 972, 29, hwndMain, idProgress, inst, 0)
	hStatus = label(hwndMain, "READY", 12, 789, 1315, 26, false)
	enableNow(hBtnFlash, false)
	enableNow(hBtnStop, false)
	enableNow(hBtnVerify, false)

	appendLog("MEDVED NUM FLASHER 0.19 — GAM / GMS\r\nПрограммный кандидат. Выберите модель и подключите нампад в обычном режиме.\r\nGMS: переход в режим прошивки, запись, контрольная сумма и возврат в обычный режим. Автоматического чтения после записи нет.\r\nОбщий ROM без предварительной привязки к обычному режиму выбранной модели не допускается.\r\n[GMS PROFILE] stock USER 0C45:8006/FF13:1/Feature65; new USER8007 requires USB GET marker. same bound USER ISP or ROM7040; CMD01 00000320/64B; original plain-mode options preserved.\r\nGAM wire backend сохранён; обнаружение в 0.19 требует подтверждённого USER и USB-порта.\r\nЛог хранится в памяти. Сохранение журнала и резервной копии — только по кнопке с выбором файла.\r\n")
	pShowWindow.Call(hwndMain, SW_SHOW)
	pUpdateWindow.Call(hwndMain)
	autoLoadFirmware()
	detect()
	var m MSG
	for {
		r, _, _ := pGetMessageW.Call(uintptr(unsafe.Pointer(&m)), 0, 0, 0)
		if int32(r) <= 0 {
			break
		}
		pTranslateMessage.Call(uintptr(unsafe.Pointer(&m)))
		pDispatchMessageW.Call(uintptr(unsafe.Pointer(&m)))
	}
	for _, o := range []uintptr{hFont, hTitleFont, brBlack, brPanel, brButton, brButtonPressed, brBorder, brProgress} {
		if o != 0 {
			pDeleteObject.Call(o)
		}
	}
}
