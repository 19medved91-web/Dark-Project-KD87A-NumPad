#ifndef MEDVED_NUM_STOCK_H
#define MEDVED_NUM_STOCK_H
#include <stdint.h>

/* These are payload bytes. Windows adds Report ID 00 before all 64 bytes. */
#define NUM_STOCK_REPORT_SIZE 64u
#define NUM_STOCK_KEY_COUNT 21u
#define NUM_STOCK_USB_VID 0x0c45u
#define NUM_STOCK_USB_PID 0x8007u
#define NUM_STOCK_PRODUCT "Numpad"
#define NUM_STOCK_DEVICE_TYPE 110u
#define NUM_STOCK_HID_INTERFACE 0u

void num_stock_init(void);
/* 1 = MVR2 or MRG3 handled; raw legacy stock RGB is unsupported. */
uint8_t num_stock_report_out(const uint8_t report[NUM_STOCK_REPORT_SIZE]);
void num_stock_report_in(uint8_t report[NUM_STOCK_REPORT_SIZE]);
/* Legacy profile read is explicitly empty/unsupported. */
uint8_t num_stock_get_profile(uint8_t report[NUM_STOCK_REPORT_SIZE]);

#endif
