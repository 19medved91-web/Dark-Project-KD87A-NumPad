#ifndef MEDVED_NUM_PLATFORM_H
#define MEDVED_NUM_PLATFORM_H
#include <stdint.h>

/* Required board implementation; GPIO coordinates belong to the hardware
 * adapter. Runtime services use the foreground context; the native RGB timer
 * and irreversible stock BOOT completion retain their own IRQ context. */
typedef struct { uint8_t port, bit; } NumPin;
/* Initialize only the MCU clocks needed by CPU/USB/timers/GPIO and the board
 * peripherals. No RTC, wall clock, calendar, Time Sync or separate Clock Engine;
 * do not import the KD87A clock/time subsystem. */
void num_platform_init(void);
/* Wraparound monotonic milliseconds for required debounce/RGB intervals.
 * This is an interval counter, not a clock-of-day or synchronized timestamp. */
uint32_t num_platform_millis(void);
/* Return a nonzero boot/session generation, not a date/time value.
 * SRAM data is never presence. */
uint32_t num_platform_boot_session(void);
void num_platform_wait(void);

void num_platform_pin_input_inactive(NumPin pin);
void num_platform_pin_output_low(NumPin pin);
void num_platform_matrix_settle(void);
/* GMS stock: four P2 column outputs, selected HIGH; six NoPull row inputs,
 * pressed HIGH. Only column latches change during a scan. Return bit0=P2.15,
 * bits1..5=P3.11..P3.7; the caller preserves the existing raw24 ABI. */
void num_platform_matrix_column_high(NumPin pin);
void num_platform_matrix_column_low(NumPin pin);
uint8_t num_platform_matrix_rows_read(void);
/* Existing scan samples this GMS-derived pair once: bit0=P1.12, bit1=P1.13.
 * One fixed GPIO DATA read; no pin configuration or physical claim here. */
uint8_t num_platform_light_switch_inputs(void);

/* USB driver consumes num_usb_* descriptors and invokes num_usb_* callbacks.
 * ID is the HID report ID; data includes that ID for numbered reports only. */
void num_platform_usb_init(void);
void num_platform_usb_poll(void);
uint8_t num_platform_usb_configured(void);
/* Read-only readiness for the keyboard/control IN endpoints. */
uint8_t num_platform_usb_ready(uint8_t endpoint);
uint8_t num_platform_usb_send(uint8_t endpoint, const uint8_t *data, uint16_t size);
void num_platform_usb_detach(void);
/* Decode only the existing confirmed flasher command; return handled flag.
 * Its implementation calls num_usb_request_stock_boot() for an entry request. */
uint8_t num_platform_ff13_control(const uint8_t report[64]);
__attribute__((noreturn)) void num_platform_enter_stock_boot(void);

/* MEDVED and Windows frames share the unchanged physical RGB writer. */
void num_platform_rgb_present(const uint8_t frame[21][3]);
/* Effective render-only NumLock state, including the existing local fallback. */
uint8_t num_platform_rgb_indicator(void);
/* Fixed read-only snapshot; no caller-supplied memory address or write mode. */
void num_platform_rgb_diagnostic(uint8_t snapshot[48]);
/* Manual extended diagnostic only; no switch pin/encoding is inferred. */
uint32_t num_platform_gpio3_data(void);
/* Manual schema3 query only: DATA0..3, MODE0..3, CFG3, SWDCTRL as tenLE32.
 * Fixed register addresses; no GPIO configuration or caller-supplied address. */
void num_platform_signal_snapshot(uint8_t snapshot[40]);
/* Explicit op9/mode3 only: metadata and twelve fixed timer words, read-only. */
void num_platform_rgb_timer_snapshot(uint8_t snapshot[52]);
/* Absolute USER addresses are checked against E000..ED80 or FF40..FFC0.
 * Read at most64 bytes; write exactly one aligned64-byte page. No address
 * outside those reservations, ISP options or chip erase is available. */
uint8_t num_platform_rgb_storage_read(uint32_t address,void *record,uint32_t size);
uint8_t num_platform_rgb_storage_write(uint32_t address,const void *record,uint32_t size);
#endif
