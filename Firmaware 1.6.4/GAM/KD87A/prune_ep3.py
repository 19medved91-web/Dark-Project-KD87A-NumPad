"""Detach and erase the native EP3 resource upload, keeping the shared USB/SPI paths."""

from prune_stock_leftovers import verify_no_references


RANGES = (
    (0x0412, 0x0428), (0x0610, 0x0618),   # obsolete EP4 completion sender and literals
    (0x0C30, 0x0CAC), (0x0D34, 0x0D44),  # EP3 receiver and its private literals
    (0x44D8, 0x45B6),                     # upload worker
    (0x4824, 0x4838), (0x4844, 0x484C),   # worker's private literals
    (0x4AA4, 0x4AA6), (0x4AA8, 0x4AAA),   # superseded SET returns
    (0x4D28, 0x4D5C), (0x4D5E, 0x4DAA),   # GET initializers, after reject branches
    (0x4E60, 0x4E70),                     # GET initializers' private literals
    (0x6E9A, 0x6ED0),                     # EP3-only NOR writer, before the UART writer
)


def prune_ep3(image, parent, require, replace, branch, redirects, thumb_bl):
    def check(address, expected):
        require(image[address:address + len(expected)] == expected,
                f"Stock EP3 entry differs at {address:#x}")

    check(0x4AB8, bytes.fromhex("0020d7e7"))
    check(0x4B80, bytes.fromhex("e5710d706561"))
    for address, expected, target in (
        (0x4D26, "0a702562", 0x4B80),
        (0x4D5C, "0a70608a", 0x4B80),
    ):
        check(address, bytes.fromhex(expected))
        branch(address, target, "Reject retired stock EP3 upload command (38/72)")
    for address in (0x4AA2, 0x4AA6):
        check(address, parent[address:address + 4])
        branch(address, 0x4AB8, "Reject retired stock EP3 upload command (38/72)")

    check(0x0410, bytes.fromhex("7f4d"))
    branch(0x0410, 0x0428, "Skip the retired upload's EP4 completion reply")

    check(0x4DFA, thumb_bl(0x4DFA, 0x44D8))
    replace(0x4DFA, bytes.fromhex("00206070"), "Clear retired upload state 5 and return")
    redirects[0x4DFA] = {0x4DFE}

    check(0x0FB8, thumb_bl(0x0FB8, 0x0C30))
    replace(0x0FB8, bytes.fromhex("00bf00bf"), "Keep EP3 interrupt acknowledgement only")
    redirects[0x0FB8] = {0x0FBC}

    # Stock USB_CFG has only EP3 marked OUT. Leave the other endpoints and
    # EP0 status reply on the native SET_CONFIGURATION path.
    check(0x1574, thumb_bl(0x1574, 0x12B6))
    replace(0x1574, thumb_bl(0x1574, 0x1292), "Disable EP3 instead of arming it on configuration")
    redirects[0x1574] = {0x1292, 0x1578}

    verify_no_references(image, RANGES, redirects, replaced_readers=(0x0410,))
    for start, end in RANGES:
        if start in (0x4AA4, 0x4AA8, 0x44D8):
            # The parent installed extension hooks inside these intervals.
            continue
        require(image[start:end] == parent[start:end], f"EP3 body differs from beta_0.0.28 at {start:#x}")
    non_ff = sum(byte != 0xFF for start, end in RANGES for byte in parent[start:end])
    for start, end in RANGES:
        replace(start, b"\xFF" * (end - start), "Erase retired stock EP3 upload code or literals")
    return {
        "commands": ["0x38", "0x72"],
        "endpoint": "0x03",
        "erased_ranges": [[hex(start), hex(end)] for start, end in RANGES],
        "erased_non_ff_bytes": non_ff,
        "former_buffer_bounds": ["0x20000284", "0x20001284"],
    }
