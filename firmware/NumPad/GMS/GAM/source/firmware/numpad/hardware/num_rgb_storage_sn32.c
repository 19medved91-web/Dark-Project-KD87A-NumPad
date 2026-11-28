#include <stdint.h>
#include "sn32f248b.h"
#include "../num_platform.h"

/* SONiX SN32F2_DFP1.3.9, Device/Include/SN32F240B.h and the vendor
 * Flash/SN32F240B_64.FLM EraseSector/ProgramPage sequences are authoritative
 * for PER bit1, which the newer manual omits from its CTRL table.
 * Official pack: http://liveupdate.sonix.com.tw/sonix/develop_tool/MCU/DFP/
 *               SONiX.SN32F2_DFP.1.3.9.pack
 * FLM SHA256:4594905462aa0aba699bf776806765b7172f2cce9c4db3dfb0e7579d754d5cc1
 * Its FlashDevice declares64-byte erase/program pages and erased bytes00.
 * Only the linker-reserved object copies and policy pages are accessible.
 * No boot/ISP flag page, code-option, erase-chip, or security operation exists.
 */
#define FMC_STATUS SN32_REG32(SN32_FLASH_BASE + 0x04u)
#define FMC_CTRL   SN32_REG32(SN32_FLASH_BASE + 0x08u)
#define FMC_DATA   SN32_REG32(SN32_FLASH_BASE + 0x0cu)
#define FMC_ADDR   SN32_REG32(SN32_FLASH_BASE + 0x10u)
#define FMC_BUSY   0x01u
#define FMC_ERROR  0x04u
#define FMC_PG     0x01u
#define FMC_PER    0x02u
#define FMC_START  0x40u
#define PAGE_BYTES 64u
/* A finite setup-poll guard, not a wall-clock timeout: hardware may stall
 * the processor during programming (official manual151). */
#define FMC_POLL_GUARD 1000000u

extern const uint8_t __rgb_objects_start[],__rgb_objects_data_end[];
extern const uint8_t __rgb_storage_slot0[],__rgb_storage_slot1[];

static uint8_t storage_range(uint32_t address,uint32_t bytes) {
    if(!bytes||bytes>PAGE_BYTES)return 0u;
    if((uintptr_t)__rgb_objects_start!=0xe000u||
       (uintptr_t)__rgb_objects_data_end!=0xed80u||
       (uintptr_t)__rgb_storage_slot0!=0xff40u||
       (uintptr_t)__rgb_storage_slot1!=0xff80u)return 0u;
    return (uint8_t)((address>=0xe000u&&address<=0xed80u-bytes)||
                     (address>=0xff40u&&address<=0xffc0u-bytes));
}

static uint8_t wait_ready(void) {
    uint32_t guard = FMC_POLL_GUARD;
    while (FMC_STATUS & FMC_BUSY) if (--guard == 0u) return 0u;
    return 1u;
}

static uint8_t start_mode(uint32_t address, uint32_t mode) {
    if (!wait_ready()) return 0u;
    FMC_STATUS = FMC_STATUS & ~FMC_ERROR; /* Vendor W0C ERR sequence. */
    FMC_CTRL = mode;
    FMC_ADDR = address;
    return (uint8_t)(wait_ready() && !(FMC_STATUS & FMC_ERROR));
}

static uint8_t finish_mode(void) {
    if (FMC_STATUS & FMC_ERROR) return 0u;
    FMC_CTRL = FMC_CTRL | FMC_START;
    __asm volatile("dsb" ::: "memory");
    return (uint8_t)(wait_ready() && !(FMC_STATUS & FMC_ERROR));
}

uint8_t num_platform_rgb_storage_read(uint32_t address, void *destination, uint32_t bytes) {
    if (!storage_range(address,bytes) || !destination ||
        (FMC_STATUS & FMC_BUSY)) return 0u;
    const volatile uint8_t *source = (const volatile uint8_t*)(uintptr_t)address;
    uint8_t *target = destination;
    for (uint32_t i = 0u; i < bytes; ++i) target[i] = source[i];
    return 1u;
}

uint8_t num_platform_rgb_storage_write(uint32_t address, const void *record, uint32_t bytes) {
    uint32_t ipsr;
    if (!storage_range(address,bytes) || (address & (PAGE_BYTES-1u)) ||
        !record || bytes != PAGE_BYTES) return 0u;
    __asm volatile("mrs %0, ipsr" : "=r"(ipsr));
    if (ipsr) return 0u; /* The journal worker must run in main context. */

    /* Copy one complete page into aligned SRAM before FMC mode. Profile
     * headers are separate pages written only after all object pages verify.
     * Journal CRC/commit occupy the final two words of their own page. */
    uint32_t words[PAGE_BYTES/4u];
    const uint8_t *source = record;
    uint8_t *target = (uint8_t*)words;
    for (uint32_t i = 0u; i < PAGE_BYTES; ++i) target[i] = source[i];
    const volatile uint32_t *flash = (const volatile uint32_t*)(uintptr_t)address;
    uint32_t identical = 0u, desired_bits = 0u;
    if (!wait_ready()) return 0u;
    for (uint32_t i = 0u; i < PAGE_BYTES/4u; ++i) {
        identical |= flash[i] ^ words[i];desired_bits |= words[i];
    }
    if (!identical) return 1u; /* An unchanged snapshot consumes no erase. */

    uint32_t primask;
    __asm volatile("mrs %0, primask\ncpsid i" : "=r"(primask) :: "memory");
    uint8_t success = start_mode(address,FMC_PER);
    if (success) success = finish_mode();
    if (success) {
        for (uint32_t i = 0u; i < PAGE_BYTES / 4u; ++i)
            if (flash[i] != 0u) success = 0u;
    }
    /* Erase produces zero bits on this MCU. A requested zero page is
     * already complete after erase/readback; avoid a redundant program. */
    if (success && desired_bits) success = start_mode(address,FMC_PG);
    if (success && desired_bits) {
        for (uint32_t i = 0u; i < PAGE_BYTES/4u; ++i) {
            FMC_DATA = words[i];
            if (!wait_ready() || (FMC_STATUS & FMC_ERROR)) { success = 0u; break; }
        }
    }
    if (success && desired_bits) success = finish_mode();
    if (success) {
        for (uint32_t i = 0u; i < PAGE_BYTES/4u; ++i)
            if (flash[i] != words[i]) success = 0u;
    }
    if (!(FMC_STATUS & FMC_BUSY)) FMC_CTRL = 0u;
    __asm volatile("dsb\nisb\nmsr primask, %0" :: "r"(primask) : "memory");
    /* Programming stalls the CPU while peripherals keep running. Pending
     * USB/SysTick IRQs are serviced only after this saved PRIMASK is restored.
     * Neither a hardware timing bound nor a hardware test is claimed here. */
    return success;
}
