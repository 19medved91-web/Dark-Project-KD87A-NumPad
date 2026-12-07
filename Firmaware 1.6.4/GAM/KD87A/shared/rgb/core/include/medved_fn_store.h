#ifndef MEDVED_FN_STORE_H
#define MEDVED_FN_STORE_H
#include "medved.h"
#define MD_FN_RECORD_BYTES (((24u+MD_KEYS+7u)&~7u)+8u)
#define MD_FN_RECORD_CRC (MD_FN_RECORD_BYTES-8u)
#define MD_FN_RECORD_MARKER (MD_FN_RECORD_BYTES-4u)
/* Logical records, not MCU addresses or Flash erase geometry. */
typedef struct {
    void *context;
    md_result (*read)(void *context, uint8_t slot, uint8_t record[MD_FN_RECORD_BYTES]);
} md_fn_storage;
typedef struct {
    uint64_t generation;
    uint32_t map_id, revision;
    uint8_t target, count, loaded, commands[MD_KEYS];
} md_fn_snapshot;
md_result md_fn_record_pack(const md_fn_snapshot *snapshot, uint8_t record[MD_FN_RECORD_BYTES]);
md_result md_fn_record_unpack(const uint8_t *record, size_t length, md_fn_snapshot *snapshot);
struct md_input;
/* Open/restore only reads. The sole asynchronous writer is installed before USB. */
md_result md_fn_storage_open(struct md_input *input, const md_fn_storage *storage);
bool md_fn_storage_writable(const struct md_input *);
/* Quiescent recovery only: caller has released held input/USB reports. */
md_result md_fn_storage_reopen(struct md_input *input);
md_result md_fn_storage_save(struct md_input *input, const md_fn_snapshot *snapshot);
struct md_fn_job;
md_result md_fn_storage_async(struct md_input *,struct md_fn_job *);
md_result md_fn_storage_poll(struct md_input *);
void md_fn_storage_cancel(struct md_input *);
void md_fn_snapshot_take(const struct md_input *input, md_fn_snapshot *snapshot);
#endif
