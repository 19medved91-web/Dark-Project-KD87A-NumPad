#ifndef MEDVED_LIGHTING_H
#define MEDVED_LIGHTING_H
#include "medved_lamp_array.h"
enum { MD_LIGHT_MEDVED=1,MD_LIGHT_WINDOWS=2,MD_LIGHT_STATUS_BYTES=16 };
typedef struct md_lighting {
    const struct md_lighting *owner;
    md_lamp_array *lamps; /* Exclusive mutable access through this arbiter. */
    uint64_t epoch;
    uint32_t revision,lease_serial;
    uint8_t target;
    bool windows_enabled,online,host_requested,leased;
} md_lighting;
typedef struct {
    const md_lighting *owner;
    uint64_t epoch;
    uint32_t serial;
    uint8_t source;
} md_light_lease;
/* Single serialized runtime owner. No MMIO, NVM, timers or implicit CC session. */
md_result md_lighting_init(md_lighting *,md_lamp_array *,md_target,bool windows_enabled);
md_result md_lighting_link(md_lighting *,uint64_t newer_epoch,bool online);
md_result md_lighting_mode_check(const md_lighting *,bool,uint32_t,const md_lamp_color *,size_t);
md_result md_lighting_mode(md_lighting *,bool windows_enabled,uint32_t expected_revision,
                           const md_lamp_color *visible,size_t count);
md_result md_lighting_set(md_lighting *,uint64_t epoch,const uint8_t *,size_t,
                          const md_lamp_color *visible,size_t count);
md_result md_lighting_get(const md_lighting *,uint8_t,uint8_t *,size_t,md_lamp_read *);
md_result md_lighting_read_finish(md_lighting *,const md_lamp_read *);
md_result md_lighting_status(const md_lighting *,uint8_t[MD_LIGHT_STATUS_BYTES]);
bool md_lighting_local_allowed(const md_lighting *);
/* Acquire BEFORE rendering/copying the selected source, retain through hardware
   completion/cancel-drain. A caller may not publish a frame without this lease. */
md_result md_lighting_acquire(md_lighting *,md_light_lease *);
bool md_lighting_lease_valid(const md_lighting *,const md_light_lease *);
md_result md_lighting_release(md_lighting *,const md_light_lease *);
#endif
