#include <stddef.h>
#include "device_ram.h"
#include "sram_layout.h"

enum {
    KD_RAM_MAGIC = 0x5244564D,  /* MVDR */
    KD_RAM_COMMIT = 0x4B4F564D, /* MVOK */
    KD_RAM_ABI_MAJOR = 1,
    KD_RAM_LOCAL_ROLE = 1,
    KD_RAM_INIT_VALID = 1,
};

/* Preserve the four legacy clusters and ABI offsets. The fields for a
   physical peer are left zero until an actual peer transport owns them. */
typedef struct {
    uint32_t magic;
    uint8_t abi_major, abi_minor;
    uint16_t size;
    uint32_t boot_generation;
    uint8_t init_flags, local_role;
    uint16_t header_flags;
    uint32_t state_and_keys[12];
    uint32_t lighting_and_transport[16];
    uint32_t ui_and_identity[16];
    uint32_t service_and_diagnostics[12];
    uint16_t api_version, map_version;
    uint32_t firmware_tag, reserved, commit;
} KdDeviceRam;

static volatile KdDeviceRam *const kd = (volatile KdDeviceRam *)(uintptr_t)BETA_KD_SHARED_ADDRESS;
static volatile uint16_t *const num_presence = (volatile uint16_t *)(uintptr_t)BETA_KD_NUM_PRESENCE_ADDRESS;

_Static_assert(sizeof(KdDeviceRam) == BETA_KD_SHARED_BYTES &&
               offsetof(KdDeviceRam, lighting_and_transport) == 0x40 &&
               offsetof(KdDeviceRam, ui_and_identity) == 0x80 &&
               offsetof(KdDeviceRam, service_and_diagnostics) == 0xC0 &&
               offsetof(KdDeviceRam, api_version) == 0xF0 &&
               offsetof(KdDeviceRam, commit) == 0xFC, "Legacy KD ABI layout changed");
_Static_assert(BETA_KD_NUM_PRESENCE_BYTES == sizeof(*num_presence) &&
               BETA_KD_NUM_PRESENCE_ADDRESS % 2 == 0, "Unaligned NUM observation cache");

void beta_kd_device_ram_init(void)
{
    /* This allocation is outside the stock startup's zero-init range. */
    volatile uint8_t *const bytes = (volatile uint8_t *)kd;
    kd->commit = 0;
    for (unsigned i = 0; i < sizeof(*kd); ++i) {
        bytes[i] = 0;
    }
    kd->magic = KD_RAM_MAGIC;
    kd->abi_major = KD_RAM_ABI_MAJOR;
    kd->size = sizeof(*kd);
    kd->boot_generation = 1;
    kd->init_flags = KD_RAM_INIT_VALID;
    kd->local_role = KD_RAM_LOCAL_ROLE;
    kd->api_version = 1;
    kd->map_version = 1;
    kd->commit = KD_RAM_COMMIT;
}

void beta_kd_num_observe(uint8_t state)
{
    /* Legacy adjacent bytes: present, then valid. One halfword publishes both.
       State 0 has no verified side port, 1 is absent, and 2 is present. */
    *num_presence = (state == 2 ? 1u : 0u) | (state != 0 ? 0x100u : 0u);
}

uint8_t beta_kd_num_flags(void)
{
    if (*num_presence != 0x101u) return 0;
    // Native keyboard HID output report: bit 0 is Windows' Num Lock LED.
    const uint8_t leds = *(volatile const uint8_t *)(uintptr_t)0x200012D8u;
    return (uint8_t)(1u | (leds & 1u) << 1);
}
