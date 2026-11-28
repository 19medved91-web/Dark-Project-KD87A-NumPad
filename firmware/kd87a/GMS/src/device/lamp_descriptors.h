#ifndef BETA_LAMP_DESCRIPTORS_H
#define BETA_LAMP_DESCRIPTORS_H

#include <stdint.h>

enum {
    BETA_LAMP_INTERFACE = 4,
    BETA_LAMP_ENDPOINT = 0x85,
    BETA_LAMP_REPORT_DESCRIPTOR_BYTES = 332,
    BETA_LAMP_CONFIGURATION_BYTES = 134,
};

/* Native EP0 reads whole 64-byte chunks, including the final short packet. */
extern const uint8_t beta_lamp_report_descriptor[384];
extern const uint8_t beta_lamp_configuration[192];
extern const uint8_t beta_lamp_hid_descriptor[64];

#endif
