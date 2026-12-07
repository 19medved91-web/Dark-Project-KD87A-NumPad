#ifndef MEDVED_LAMP_ARRAY_H
#define MEDVED_LAMP_ARRAY_H
#include "medved.h"
/* New report layout. IDs are local to the future LampArray HID collection.
   No USB descriptor is advertised until a qualified board map/adapter exists. */
enum { MD_LAMP_ARRAY=16,MD_LAMP_REQUEST,MD_LAMP_RESPONSE,MD_LAMP_MULTI,MD_LAMP_RANGE,MD_LAMP_CONTROL };
#define MD_LAMP_SLOTS 8u
typedef struct { uint8_t r,g,b,intensity; } md_lamp_color;
typedef struct {
    uint32_t x,y,z,latency_us,purposes;
    uint16_t input_binding;
    md_lamp_color levels;
    bool programmable;
} md_lamp_attribute;
typedef struct { uint32_t x,y;uint16_t input_binding; } md_lamp_location;
typedef struct {
    const md_lamp_attribute *lamps; /* Immutable, lifetime-stable, board-qualified by caller. */
    uint32_t width_um,height_um,depth_um,kind,min_interval_us;
    uint16_t count;
    /* Optional exact factored storage; flat boards retain their existing ABI source. */
    const md_lamp_attribute *shared;
    const md_lamp_location *locations;
} md_lamp_config;
typedef struct md_lamp_array {
    const struct md_lamp_array *owner;
    const md_lamp_config *config;
    uint64_t epoch;
    uint32_t query_serial,frame_serial;
    uint16_t requested;
    bool autonomous,pending;
    md_lamp_color current[MD_RGB_POINTS],staged[MD_RGB_POINTS];
} md_lamp_array;
typedef struct {
    const md_lamp_array *owner;
    uint64_t epoch;
    uint32_t serial;
    uint16_t lamp;
    uint8_t report;
} md_lamp_read;
md_result md_lamp_init(md_lamp_array *,const md_lamp_config *,uint64_t epoch);
md_result md_lamp_reset(md_lamp_array *,uint64_t newer_epoch);
/* REPORTS INCLUDE report ID, no padded transport bytes. GET does not advance
   the attribute cursor until the USB owner reports successful completion. */
size_t md_lamp_report_size(uint8_t id);
md_result md_lamp_get(const md_lamp_array *,uint8_t id,uint8_t *,size_t capacity,md_lamp_read *);
md_result md_lamp_read_finish(md_lamp_array *,const md_lamp_read *);
/* base is required only on autonomous->host transition: capture the actual
   currently visible RGBI frame once. It is not a MEDVED profile write. */
md_result md_lamp_control_check(const md_lamp_array *,uint8_t,const md_lamp_color *,size_t);
md_result md_lamp_set(md_lamp_array *,const uint8_t *,size_t bytes,const md_lamp_color *base,size_t count);
md_result md_lamp_frame(const md_lamp_array *,md_lamp_color *,size_t count,uint32_t *serial);
bool md_lamp_frame_valid(const md_lamp_array *,uint64_t epoch,uint32_t serial);
#endif
