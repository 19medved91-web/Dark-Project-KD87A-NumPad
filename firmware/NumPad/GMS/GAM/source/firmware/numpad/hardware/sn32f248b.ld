/* Current Work baseline/linker.ld layout, with an explicit retained section
   and a bounded stack. The three fixed words are preserved from that source. */
ENTRY(Reset_Handler)
MEMORY {
  FLASH (rx)  : ORIGIN = 0x00000000, LENGTH = 0xE000
  RGB_OBJECTS (r) : ORIGIN = 0x0000E000, LENGTH = 0xE00
  LAYOUT (r) : ORIGIN = 0x0000EE00, LENGTH = 64
  RGB_STORAGE (r) : ORIGIN = 0x0000FF40, LENGTH = 128
  FLAG_PAGE (r) : ORIGIN = 0x0000FFC0, LENGTH = 64
  RAM   (rwx) : ORIGIN = 0x20000000, LENGTH = 8K
}
__initial_sp = ORIGIN(RAM) + LENGTH(RAM);
__StackTop = __initial_sp;
__StackLimit = __StackTop - 1024;
/* Two64-byte journal pages; deliberately no loadable initialization section.
   The current Work flag's entire erase page remains outside RGB storage. */
__rgb_storage_slot0 = ORIGIN(RGB_STORAGE);
__rgb_storage_slot1 = ORIGIN(RGB_STORAGE) + 64;
__rgb_storage_end = ORIGIN(RGB_STORAGE) + LENGTH(RGB_STORAGE);
__rgb_objects_start = ORIGIN(RGB_OBJECTS);
__rgb_objects_data_end = __rgb_objects_start + 6 * 576;
__rgb_objects_end = ORIGIN(RGB_OBJECTS) + LENGTH(RGB_OBJECTS);
SECTIONS {
  .vectors ORIGIN(FLASH) : { KEEP(*(.vectors)) } > FLASH
  .text : {
    *(EXCLUDE_FILE (*lamp_array.o *lamp_num.o *num_identity.o *nfx_*.o *num_effect.o) .text*)
    *(EXCLUDE_FILE (*lamp_array.o *lamp_num.o *num_identity.o *nfx_*.o *num_effect.o) .rodata*)
    . = ALIGN(4);
  } > FLASH
  _data_load = ALIGN(LOADADDR(.text) + SIZEOF(.text), 4);
  .boot_7ffc 0x00007FFC : { KEEP(*(.boot_7ffc)) } > FLASH
  .boot_8000 0x00008000 : { KEEP(*(.boot_8000)) } > FLASH
  .isp_flag 0x0000FFFC : { KEEP(*(.isp_flag)) } > FLAG_PAGE
  .num_layout ORIGIN(LAYOUT) : {
    __num_layout_start = .; KEEP(*(.num_layout)) __num_layout_end = .;
  } > LAYOUT
  .data ORIGIN(RAM) : AT(_data_load) {
    . = ALIGN(4); _sdata = .; *(.data*) . = ALIGN(4); _edata = .;
  } > RAM
  .medved_effects 0x8040 : { *nfx_*.o(.text* .rodata*) *num_effect.o(.text* .rodata*) } > FLASH
  _sidata = LOADADDR(.data);
  .bss (NOLOAD) : {
    . = ALIGN(4); _sbss = .; *(.bss*) *(COMMON) . = ALIGN(4); _ebss = .;
  } > RAM
  .noinit (NOLOAD) : {
    . = ALIGN(4); _snoinit = .; KEEP(*(.noinit*)) . = ALIGN(4); _enoinit = .;
  } > RAM
  .lamp_ram 0x20000E00 (NOLOAD) : { KEEP(*(.lamp_ram)) } > RAM
  ASSERT(_enoinit <= 0x20000E00, "native RAM overlaps LampArray")
  ASSERT(ADDR(.lamp_ram)+SIZEOF(.lamp_ram)<=0x20001100, "LampArray RAM overlaps effect state")
  .lamp_code 0xC000 : { *lamp_array.o(.text* .rodata*) *lamp_num.o(.text* .rodata*) *num_identity.o(.text* .rodata*) *(.lamp_rodata) } > FLASH
  ASSERT(ADDR(.lamp_code)+SIZEOF(.lamp_code)<=0xE000, "LampArray code overlaps RGB objects")
  .effect_ram 0x20001100 (NOLOAD) : {
    KEEP(*(.effect_ram))
    . = ALIGN(4);
    __matrix_snapshot_start = .;
    KEEP(*(.effect_ram.matrix_snapshot))
    __matrix_snapshot_end = .;
    __physical_switch_start = .;
    KEEP(*(.effect_ram.physical_switch))
    __physical_switch_end = .;
  } > RAM
  ASSERT(__matrix_snapshot_start==0x20001910 &&
         __matrix_snapshot_end-__matrix_snapshot_start==4,
         "raw matrix cache must append4 bytes without moving prior RAM owners")
  ASSERT(__physical_switch_start==__matrix_snapshot_end &&
         __physical_switch_end-__physical_switch_start==4,
         "physical switch state must append exactly4 bytes after raw cache")
  ASSERT(_enoinit <= 0x20001100, "normal RAM overlaps isolated effect state")
  ASSERT(ADDR(.effect_ram)+SIZEOF(.effect_ram)<=__StackLimit, "effect state overlaps stack")
  ASSERT(ADDR(.medved_effects)+SIZEOF(.medved_effects)<=0xC000, "MEDVED engine overlaps LampArray code")
  ASSERT(__rgb_objects_data_end==0xED80 && __rgb_objects_data_end<=__rgb_objects_end,
         "six RGB A/B copies must fit E000..ED80")
  ASSERT(__rgb_objects_end==ORIGIN(LAYOUT), "RGB object reservation overlaps layout descriptor")
  ASSERT(ADDR(.num_layout)==0xEE00 && SIZEOF(.num_layout)==64,
         "NUM layout descriptor must occupy exactly EE00..EE40")
  ASSERT(__num_layout_end<=ORIGIN(RGB_STORAGE), "NUM layout descriptor overlaps policy journal")
  /DISCARD/ : { *(.comment) *(.note*) *(.ARM.exidx*) *(.ARM.extab*) }
  ASSERT((LOADADDR(.data) + SIZEOF(.data)) <= 0x00007FFC, "firmware overlaps fixed word 0x7FFC")
  ASSERT(SIZEOF(.vectors) == 192, "SN32F248B must have 16 core + 32 IRQ vectors")
  ASSERT(SIZEOF(.boot_7ffc) == 4, "missing Work word 0x7FFC")
  ASSERT(SIZEOF(.boot_8000) == 4, "missing Work word 0x8000")
  ASSERT(SIZEOF(.isp_flag) == 4, "missing Work ISP flag 0xFFFC")
  ASSERT(_enoinit <= __StackLimit, "RAM allocations overlap the reserved 1024-byte stack")
  ASSERT(__rgb_storage_end == ORIGIN(FLAG_PAGE), "RGB storage overlaps the protected ISP flag page")
  ASSERT((__rgb_storage_slot0 & 63) == 0 && (__rgb_storage_slot1 & 63) == 0, "RGB storage must use whole64-byte pages")
}
