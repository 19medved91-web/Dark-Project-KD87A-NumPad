package main

import (
	"bytes"
	"encoding/binary"
	"fmt"
)

func validateGMSProgramImage(image []byte) error {
	if len(image) != 65536 || !bytes.Contains(image, []byte("MEDVED-GMS-0001\x00")) ||
		!bytes.Contains(image, []byte{34, 3, 'M', 0, 'E', 0, 'D', 0, 'V', 0, 'E', 0, 'D', 0, ' ', 0, 'G', 0, 'M', 0, 'S', 0, ' ', 0, '0', 0, '.', 0, '1', 0, '.', 0, '0', 0}) {
		return fmt.Errorf("выберите прошивку МЕДВЕДЬ для GMS; восстановление исходной заводской прошивки этим способом не поддерживается")
	}
	return nil
}

// Agreed with the separate GMS firmware target_report service, 28.10.2026.
// Positive target identity is distinct from shared Product/8007/ROM7040.
func gmsUserIdentityRequest() (p [64]byte) {
	copy(p[:8], []byte{4, 0x7e, 0, 1, 'G', 'M', 'S', 'I'})
	return
}

func validateGMSUserIdentity(p []byte) error {
	req := gmsUserIdentityRequest()
	if len(p) != 64 || !bytes.Equal(p[:8], req[:8]) ||
		!bytes.Equal(p[8:16], []byte{0, 1, 0, 1, 0, 21, 1, 0}) ||
		!bytes.Equal(p[16:32], []byte("MEDVED-GMS-0001\x00")) ||
		!bytes.Equal(p[32:48], append([]byte("0.1.0"), make([]byte, 11)...)) ||
		!bytes.Equal(p[48:56], []byte("MVD2RD48")) || !bytes.Equal(p[56:], make([]byte, 8)) {
		return fmt.Errorf("GMS USER target identity/schema/version/capabilities mismatch")
	}
	return nil
}

func gmsUserReadPacket(op byte, address uint32, count, seq uint16) ([64]byte, error) {
	var p [64]byte
	if seq == 0 || op > 1 || (op == 0 && (address != 0 || count != 0)) ||
		(op == 1 && (count == 0 || count > 48 || address > 65536-uint32(count))) {
		return p, fmt.Errorf("GMS USER read request outside bounded USER range")
	}
	copy(p[:8], []byte{4, 0x7d, op, 1, 'M', 'V', 'R', '2'})
	binary.LittleEndian.PutUint32(p[8:12], address)
	binary.LittleEndian.PutUint16(p[12:14], count)
	binary.LittleEndian.PutUint16(p[14:16], seq)
	return p, nil
}

func validateGMSUserReadReply(request [64]byte, reply []byte) ([]byte, error) {
	canonical, err := gmsUserReadPacket(request[2], binary.LittleEndian.Uint32(request[8:12]),
		binary.LittleEndian.Uint16(request[12:14]), binary.LittleEndian.Uint16(request[14:16]))
	if err != nil || request != canonical {
		return nil, fmt.Errorf("invalid GMS USER request supplied to reply validator")
	}
	if len(reply) != 64 || !bytes.Equal(reply[:4], request[:4]) || string(reply[4:8]) != "MVD2" ||
		!bytes.Equal(reply[14:16], request[14:16]) {
		return nil, fmt.Errorf("GMS USER read reply header/sequence mismatch")
	}
	if request[2] == 0 {
		if binary.LittleEndian.Uint32(reply[8:12]) != 65536 || binary.LittleEndian.Uint16(reply[12:14]) != 48 ||
			binary.LittleEndian.Uint32(reply[16:20]) != 1 || binary.LittleEndian.Uint32(reply[20:24]) != 1 ||
			binary.LittleEndian.Uint32(reply[24:28]) != 0 || binary.LittleEndian.Uint32(reply[28:32]) != 65536 {
			return nil, fmt.Errorf("GMS USER read geometry mismatch")
		}
		return nil, nil
	}
	count := int(binary.LittleEndian.Uint16(request[12:14]))
	if reply[13] != 0 || !bytes.Equal(reply[8:12], request[8:12]) || int(reply[12]) != count {
		return nil, fmt.Errorf("GMS USER read address/count/status mismatch")
	}
	return append([]byte(nil), reply[16:16+count]...), nil
}

func gmsConfirmByteVerification(expected, actual []byte) error {
	if len(expected) != 65536 || len(actual) != 65536 {
		return fmt.Errorf("GMS byte verification requires one complete 65536-byte read")
	}
	if !bytes.Equal(expected, actual) {
		return fmt.Errorf("GMS USER bytes differ from the selected image")
	}
	return nil
}
