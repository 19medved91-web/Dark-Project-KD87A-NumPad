//go:build windows

package main

import (
	"fmt"
	"syscall"
	"unsafe"
)

// Windows SDK10.0.28000.0 um/SetupAPI.h:749,6567 and cfgmgr32.h:1051,
// 2404,3042. These are read-only PnP properties; no registry write occurs.
const gmsSPDRPLocationPaths = 0x23
const gmsCMDRPLocationPaths = 0x24 // CM_DRP identifiers differ by one from SPDRP.
const gmsREGMultiSZ = 7

type gmsSPDevInfoData struct {
	CbSize    uint32
	ClassGUID GUID
	DevInst   uint32
	Reserved  uintptr
}

var gmsCfgMgr = syscall.NewLazyDLL("cfgmgr32.dll")

func gmsSetupLocationPaths(ds uintptr, info *gmsSPDevInfoData) []string {
	var dataType, needed uint32
	buf := make([]byte, 32768)
	ok, _, _ := setupapi.NewProc("SetupDiGetDeviceRegistryPropertyW").Call(ds, uintptr(unsafe.Pointer(info)), gmsSPDRPLocationPaths,
		uintptr(unsafe.Pointer(&dataType)), uintptr(unsafe.Pointer(&buf[0])), uintptr(len(buf)), uintptr(unsafe.Pointer(&needed)))
	if ok == 0 || dataType != gmsREGMultiSZ || needed > uint32(len(buf)) {
		return nil
	}
	paths, _ := gmsDecodeLocationMultiSZ(buf[:needed])
	return paths
}

func gmsDevNodeLocationPaths(devInst uint32) []string {
	var dataType uint32
	buf := make([]byte, 32768)
	length := uint32(len(buf))
	rc, _, _ := gmsCfgMgr.NewProc("CM_Get_DevNode_Registry_PropertyW").Call(uintptr(devInst), gmsCMDRPLocationPaths,
		uintptr(unsafe.Pointer(&dataType)), uintptr(unsafe.Pointer(&buf[0])), uintptr(unsafe.Pointer(&length)), 0)
	if rc != 0 || dataType != gmsREGMultiSZ || length > uint32(len(buf)) {
		return nil
	}
	paths, _ := gmsDecodeLocationMultiSZ(buf[:length])
	return paths
}

func gmsDevNodeID(devInst uint32) string {
	var text [512]uint16
	rc, _, _ := gmsCfgMgr.NewProc("CM_Get_Device_IDW").Call(uintptr(devInst), uintptr(unsafe.Pointer(&text[0])), uintptr(len(text)), 0)
	if rc != 0 {
		return ""
	}
	return syscall.UTF16ToString(text[:])
}

func gmsHIDPhysicalLocation(ds uintptr, info *gmsSPDevInfoData, vid, pid uint16) (string, string, error) {
	leafPaths := gmsSetupLocationPaths(ds, info)
	devInst := info.DevInst
	seen := map[uint32]bool{}
	for depth := 0; depth < 16 && devInst != 0; depth++ {
		if seen[devInst] {
			return "", "", fmt.Errorf("PnP parent cycle")
		}
		seen[devInst] = true
		instance := gmsDevNodeID(devInst)
		if gmsPhysicalUSBInstance(instance, vid, pid) {
			paths := gmsDevNodeLocationPaths(devInst)
			if len(paths) == 0 {
				paths = leafPaths
			}
			location, err := gmsSingleLocation(paths)
			return location, instance, err
		}
		var parent uint32
		rc, _, _ := gmsCfgMgr.NewProc("CM_Get_Parent").Call(uintptr(unsafe.Pointer(&parent)), uintptr(devInst), 0)
		if rc != 0 || parent == devInst {
			break
		}
		devInst = parent
	}
	// Never use an upstream hub's location as a substitute for a target node.
	return "", "", fmt.Errorf("matching physical USB VID/PID parent not found")
}
