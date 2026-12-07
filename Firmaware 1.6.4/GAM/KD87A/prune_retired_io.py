"""Erase disconnected stock USB Flash/PWM and UART 0B handlers."""

from prune_stock_leftovers import verify_no_references


USB_FLASH_RANGES = (
    (0x49F8, 0x4A02), (0x4A08, 0x4A12), (0x4A18, 0x4A22),
    (0x4A28, 0x4A32), (0x4A38, 0x4A42), (0x4A48, 0x4A52), (0x4A72, 0x4A7C),
    (0x4BBE, 0x4BD2), (0x4BEE, 0x4C02), (0x4C28, 0x4C40),
    (0x4C98, 0x4CB0), (0x4CCA, 0x4CE0), (0x4CFA, 0x4D10), (0x4D12, 0x4D1C),
    (0x20FE, 0x212E), (0x4632, 0x47D2), (0x4880, 0x488E),
)
USB_PWM_RANGES = (
    (0x4A8A, 0x4A98), (0x4A9E, 0x4AA2), (0x4D1E, 0x4D26),
    (0x1AE8, 0x1B3A), (0x1BC0, 0x1BD8),
    (0x48AE, 0x48EA), (0x4C54, 0x4C58), (0x6CFC, 0x6D00),
)
UART_PWM_RANGES = ((0x63B8, 0x6416), (0x65E0, 0x65E8))


def prune_retired_io(image, parent, require, replace, branch, redirects, thumb_bl):
    groups = {
        "usb_user_flash_write": USB_FLASH_RANGES,
        "usb_direct_pwm": USB_PWM_RANGES,
        "uart_pwm_0b": UART_PWM_RANGES,
    }
    ranges = tuple(interval for group in groups.values() for interval in group)
    for start, end in ranges:
        require(image[start:end] == parent[start:end], f"Retired stock body changed at {start:#x}")

    def check_branch(address, target):
        delta = (target - address - 4) // 2
        expected = (0xE000 | (delta & 0x7FF)).to_bytes(2, "little")
        require(image[address:address + 2] == expected, f"Retired entry at {address:#x} is still open")

    for address in (0x49F6, 0x4A06, 0x4A16, 0x4A26, 0x4A36, 0x4A46, 0x4A70, 0x4A88, 0x4A9C):
        check_branch(address, 0x4AB8)
    for address in (0x4BBC, 0x4BEC, 0x4C26, 0x4C96, 0x4CC8, 0x4CF8, 0x4D10, 0x4D1C):
        check_branch(address, 0x4B80)
    check_branch(0x1AE6, 0x1A9A)

    require(image[0x4DE0:0x4DE4] == thumb_bl(0x4DE0, 0x46C6), "Stock USER writer call differs")
    check_branch(0x4DE4, 0x4A6C)
    replace(0x4DE0, bytes.fromhex("00206070"), "Clear retired USER Flash write state 2 and return")
    redirects[0x4DE0] = {0x4DE4}

    require(image[0x48AC:0x48AE] == bytes.fromhex("207b"), "Stock read dispatcher differs")
    branch(0x48AC, 0x48FC, "Use the retained Flash read, without direct PWM readback")

    require(image[0x63B6:0x63B8] == bytes.fromhex("8a48"), "Stock UART 0B entry differs")
    branch(0x63B6, 0x6668, "Keep the normal UART return without obsolete PWM processing")

    verify_no_references(image, ranges, redirects, replaced_readers=(0x63B6,))
    for start, end in ranges:
        replace(start, b"\xFF" * (end - start), "Erase retired stock USB/UART code or literals")
    return {
        group: {
            "ranges": [[hex(start), hex(end)] for start, end in intervals],
            "erased_non_ff_bytes": sum(byte != 0xFF for start, end in intervals for byte in parent[start:end]),
        }
        for group, intervals in groups.items()
    }
