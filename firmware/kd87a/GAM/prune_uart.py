"""Remove the stock UART2 transport from the USB KD build."""

from prune_stock_leftovers import verify_no_references


UART_RANGES = (
    (0x0452, 0x0478), (0x08AA, 0x08BC), (0x09D4, 0x09DC),
    (0x4EB2, 0x527C), (0x5288, 0x552A), (0x568E, 0x56AC), (0x56B0, 0x56C0),
    (0x6190, 0x6590), (0x6594, 0x66C4), (0x6ED0, 0x6F04), (0x12562, 0x126DC),
    (0x6DC6, 0x6E9A), (0x6F14, 0x6F20),
)


def prune_uart(image, parent, require, replace, branch, redirects, thumb_bl):
    for start, end in UART_RANGES:
        require(image[start:end] == parent[start:end], f"UART block differs from beta_0.0.33 at {start:#x}")
    for site, target in ((0x0870, 0x12612), (0x09D4, 0x568E), (0x09D8, 0x1264E)):
        require(image[site:site + 4] == thumb_bl(site, target), f"Unexpected UART call at {site:#x}")
    require(image[0x08AA:0x08BC] == parent[0x08AA:0x08BC] and
            image[0x08B2:0x08B6] == thumb_bl(0x08B2, 0x4F34),
            "Stock transport selection differs")
    require(image[0x088A:0x088C] == bytes.fromhex("0ee0") and
            image[0x09C4:0x09C6] == bytes.fromhex("06e0"), "Unexpected continuation to a UART path")
    require(image[0x0450:0x0452] == bytes.fromhex("714a"), "Stock UART retry entry differs")
    require(image[0xB0A6:0xB0AC] == bytes.fromhex("987ad8490870"), "Stock transport restore differs")
    require(image[0x60:0x64] == bytes.fromhex("61250100") and
            image[0x12560:0x12562] == parent[0x12560:0x12562], "Stock UART IRQ entry differs")

    branch(0x0450, 0x0478, "Skip the retired UART resend state")
    replace(0x0870, b"\x00\xBF" * 2, "Leave UART2 clock and interrupt disabled at startup")
    redirects[0x0870] = {0x0874}
    branch(0x088A, 0x08BC, "Send wired HID without the old transport-selection hop")
    branch(0x09C4, 0x09DC, "Resume SysTick after the retired RGB and UART2 timers")
    replace(0xB0A6, bytes.fromhex("0020"), "Restore USB mode even if older settings selected UART")
    replace(0x12560, bytes.fromhex("7047"), "Return from the unused UART2 vector")
    redirects[0x12560] = set()

    verify_no_references(image, UART_RANGES, redirects, replaced_readers=(0x0450,))
    erased = sum(byte != 0xFF for start, end in UART_RANGES for byte in image[start:end])
    for start, end in UART_RANGES:
        replace(start, b"\xFF" * (end - start), "Erase the retired stock UART transport or private writer")
    return {
        "ranges": [[hex(start), hex(end)] for start, end in UART_RANGES],
        "erased_non_ff_bytes": erased,
        "irq8": "inert return at the original vector target",
        "transport": "USB HID",
    }
