#include <stdint.h>
#define RGB_PWM_STEPS 31u /* Legacy reservation/diagnostic units only. */
#ifndef MEDVED_PWM_PLAN_ONLY
#include "sn32f248b.h"
#include "../rgb.h"
#include "../num_keys.h"
#include "../num_usb.h"

/* Factory GMS output core: IRQ623A/503C, gate blank4FDE, MR load4C84,
 * reset500E, IO/EN6254 and timer setup6296. Each slot loads MR, resets the
 * counter, starts CEN, attaches PWM outputs and raises its source in that
 * order. RGB8 values reach the native bank through the existing master level.
 * GAM retains Hi-Z/NoPull for inactive sources; matrix scanning clamps all
 * sources LOW as in NUM19. Only its four proven PWM sinks are enabled.
 *
 * Required NUM wrappers: own only the four proven sink B routes; retain the
 * existing active-LOW1ms matrix API; acknowledge the old IRQ before CEN and
 * keep IRQ masked through foreground arming. A paused partial slot retains
 * TC/PC/MR/PWM state (only IO override is released) instead of restarting it.
 * Full KD75/NUM19 colour transfer feeds the native16-bit bank unchanged. */
#define RGB_TIMER(o) SN32_REG32(0x40002000u+(o))
#define RGB_PFPA SN32_REG32(0x40042000u)
enum {
    RGB_REG_TMRCTRL=0x00u,RGB_REG_TC=0x04u,RGB_REG_PRE=0x08u,
    RGB_REG_MCTRL=0x14u,RGB_REG_MCTRL2=0x18u,RGB_REG_MCTRL3=0x1cu,
    RGB_REG_MR24=0x80u,RGB_REG_PWMCTRL2=0x98u,RGB_REG_PWMENB=0x9cu,
    RGB_REG_PWMIOENB=0xa0u,RGB_REG_RIS=0xa4u,RGB_REG_IC=0xa8u
};
#define RGB_IRQ_MASK (1u<<16)
#define RGB_PERIOD_FLAG (1u<<24)
#define PWM_SINK_BITS 0x001e0000u
#define PWM_SINK_MODE_BITS 0x000003fcu
#define SINK_BITS 0x1e00u
#define SOURCE_P0_BITS 0xff00u
#define SOURCE_P1_BITS 0x44bfu
#define SOURCE_P3_BITS 0x0008u
#define GPIO_MODE(port) SN32_REG32(SN32_GPIO_BASE+(uint32_t)(port)*SN32_GPIO_STRIDE+0x04u)
#define GPIO_CFG(port) SN32_REG32(SN32_GPIO_BASE+(uint32_t)(port)*SN32_GPIO_STRIDE+0x08u)
#define GPIO_SET(port) SN32_REG32(SN32_GPIO_BASE+(uint32_t)(port)*SN32_GPIO_STRIDE+0x24u)
#define GPIO_CLEAR(port) SN32_REG32(SN32_GPIO_BASE+(uint32_t)(port)*SN32_GPIO_STRIDE+0x28u)
typedef struct { volatile uint32_t *mode; uint16_t on,off; } SourceDrive;
_Static_assert(sizeof(SourceDrive)==8u,"Keep the source descriptor footprint");
static SourceDrive sources[18];
typedef union {
    uint16_t reserved[2][RGB_PWM_STEPS][18];
    struct {
        uint16_t plane[2][3][6][21];
        uint16_t led_mode[4];
        uint8_t saved_pfpa_bits,routing_owned;
    } native;
} SinkFrames;
_Static_assert(sizeof(SinkFrames)==2232u,"Keep the original PWM workspace reservation");
_Static_assert(_Alignof(SinkFrames)==_Alignof(uint16_t),"Keep PWM workspace alignment");
static SinkFrames sink_frames __attribute__((used));
static volatile uint8_t front_bank,pending_bank,pending_valid,initialized,paused;
static uint8_t scan_slot,pwm_phase,indicator_fallback,previous_num_key;
static const SourceDrive *active_source;
static SourceDrive *matrix_port_source;
static uint16_t active_slot,sink_mode_off,matrix_rows_mask[4];

static void all_gates_low(void) {
    /* Initialize all source latches LOW once, including warm ROM handoff. */
    GPIO_CLEAR(0u)=SOURCE_P0_BITS;
    GPIO_CLEAR(1u)=SOURCE_P1_BITS;
    GPIO_CLEAR(3u)=SOURCE_P3_BITS;
}
static void source_off(void) {
    if(active_source) {
        const SourceDrive *s=active_source;
        *(s->mode+9u)=(uint16_t)(s->on^s->off);
        /* Keep the old source output LOW until the sink bias is restored. */
        *s->mode=s->on;
    }
}
static const uint16_t *native_row(uint8_t bank,uint8_t slot) {
    /* Native scan order is six rows of plane0, six of1, then six of2. */
    if(slot<6u)return sink_frames.native.plane[bank][0u][slot];
    if(slot<12u)return sink_frames.native.plane[bank][1u][slot-6u];
    return sink_frames.native.plane[bank][2u][slot-12u];
}
static void enable_active_source(void) {
    const uint16_t *row=native_row(front_bank,(uint8_t)active_slot);
    /* Factory4D58 raises this source when any column has a positive MR.
     * GAM populates only these four columns; the other entries are zero. */
    if((row[0]|row[1]|row[2]|row[3])!=0u) {
        const SourceDrive *s=active_source;
        *s->mode=s->on;
        *(s->mode+8u)=(uint16_t)(s->on^s->off);
    }
}
static void timer_reset_stopped(void) {
    /* Original5024/62C2 and SONiX v2.4p78: the owned clock is enabled.
     * CRST clears itself after TC/PC reset on the next positive PCLK edge. */
    RGB_TIMER(RGB_REG_TMRCTRL)=2u;
    __asm volatile("dsb" ::: "memory");
    while(RGB_TIMER(RGB_REG_TMRCTRL)&2u) { }
}
static void zero_native_matches(void) {
    /* Exact original625E list: MR0..14, MR16..21, then TC=0.
     * MR15/22/23 are not cleared there; the used MR15/23 are loaded below. */
    for(unsigned offset=0x20u;offset<=0x58u;offset+=4u)RGB_TIMER(offset)=0u;
    for(unsigned offset=0x60u;offset<=0x74u;offset+=4u)RGB_TIMER(offset)=0u;
    RGB_TIMER(RGB_REG_TC)=0u;
}
static void load_native_matches(const uint16_t *row) {
    /* Original4D08..4D54, including its exact18-register order.
     * NUM fills only col0..3; all other native row entries remain zero. */
    RGB_TIMER(0x70u)=row[0]; RGB_TIMER(0x6cu)=row[1];
    RGB_TIMER(0x68u)=row[2]; RGB_TIMER(0x64u)=row[3];
    RGB_TIMER(0x60u)=row[4]; RGB_TIMER(0x5cu)=row[5];
    RGB_TIMER(0x58u)=row[6]; RGB_TIMER(0x54u)=row[7];
    RGB_TIMER(0x50u)=row[8]; RGB_TIMER(0x4cu)=row[9];
    RGB_TIMER(0x48u)=row[10];RGB_TIMER(0x44u)=row[11];
    RGB_TIMER(0x40u)=row[12];RGB_TIMER(0x7cu)=row[13];
    RGB_TIMER(0x3cu)=row[14];RGB_TIMER(0x30u)=row[15];
    RGB_TIMER(0x2cu)=row[16];RGB_TIMER(0x24u)=row[17];
}
static void release_pwm_routing(void) {
    RGB_TIMER(RGB_REG_PWMENB)=0u;
    RGB_TIMER(RGB_REG_PWMIOENB)=0u;
    if(sink_frames.native.routing_owned) {
        RGB_PFPA=(RGB_PFPA&~PWM_SINK_BITS)|
            ((uint32_t)sink_frames.native.saved_pfpa_bits<<17u);
        sink_frames.native.routing_owned=0u;
    }
}
static uint32_t inactive_cfg(uint32_t cfg,uint16_t pins) {
    for(unsigned bit=0u;bit<16u;++bit)if(pins&(1u<<bit)) {
        unsigned shift=bit*2u;cfg=(cfg&~(3u<<shift))|(2u<<shift);
    }
    return cfg;
}
static void enter_led_mode(void) {
    /* Release the matrix-only LOW clamps. In LED mode only the selected
     * source may become an output; every other accepted source is Hi-Z. */
    sink_mode_off=(uint16_t)(GPIO_MODE(2u)&~((uint32_t)SINK_BITS|matrix_rows_mask[2]));
    GPIO_MODE(2u)=sink_mode_off;
    GPIO_MODE(0u)=sink_frames.native.led_mode[0];
    GPIO_MODE(1u)=sink_frames.native.led_mode[1];
    uint16_t bit=(uint16_t)(matrix_port_source->on^matrix_port_source->off);
    uint16_t base=(uint16_t)(GPIO_MODE(3u)&~((uint32_t)matrix_rows_mask[3]|bit));
    GPIO_MODE(3u)=base;sink_frames.native.led_mode[3]=base;
    matrix_port_source->off=base;matrix_port_source->on=(uint16_t)(base|bit);
}
static __attribute__((noinline)) void restore_matrix(void) {
    /* Preserve TC/PC/MR/internal PWM state for an interrupted partial slot. */
    source_off();RGB_TIMER(RGB_REG_PWMIOENB)=0u;
    GPIO_MODE(0u)=(uint16_t)(sink_frames.native.led_mode[0]|SOURCE_P0_BITS);
    GPIO_MODE(1u)=(uint16_t)(sink_frames.native.led_mode[1]|SOURCE_P1_BITS);
    GPIO_SET(2u)=matrix_rows_mask[2];GPIO_SET(3u)=matrix_rows_mask[3];
    GPIO_MODE(3u)=(uint16_t)(sink_frames.native.led_mode[3]|matrix_rows_mask[3]|SOURCE_P3_BITS);
    GPIO_MODE(2u)=(uint16_t)(sink_mode_off|matrix_rows_mask[2]);
}
static void drive_next_slot(void) {
    /* Original503C: source blank, zero MR/TC, disable EN then IO.
     * The hardware STOP already owns the completed period here. */
    source_off();zero_native_matches();
    RGB_TIMER(RGB_REG_PWMENB)=0u;RGB_TIMER(RGB_REG_PWMIOENB)=0u;
    GPIO_MODE(2u)=sink_mode_off; /* Original37F0 LED column release. */
    if(active_source)*active_source->mode=active_source->off;
    if(!scan_slot&&pending_valid){front_bank=pending_bank;pending_valid=0u;}
    active_slot=scan_slot;active_source=&sources[scan_slot];
    /* Factory500E/6254/4D58: load MR, CRST, CEN, IO/EN, source HIGH. */
    RGB_TIMER(RGB_REG_TMRCTRL)=0u;
    load_native_matches(native_row(front_bank,scan_slot));
    timer_reset_stopped();
    RGB_TIMER(RGB_REG_TMRCTRL)=1u;
    RGB_TIMER(RGB_REG_PWMIOENB)=PWM_SINK_BITS;
    RGB_TIMER(RGB_REG_PWMENB)=PWM_SINK_BITS;
    enable_active_source();
    if(++scan_slot>=18u)scan_slot=0u;
}
static void initialize_driver(void) {
    scan_slot=pwm_phase=paused=front_bank=pending_valid=0u;
    indicator_fallback=previous_num_key=0u;
    active_source=matrix_port_source=0;active_slot=0u;
    SN32_NVIC_ICER=RGB_IRQ_MASK;
    SN32_SYS1_AHBCLKEN|=1u<<7;RGB_TIMER(RGB_REG_TMRCTRL)=0u;
    RGB_TIMER(RGB_REG_PWMENB)=0u;RGB_TIMER(RGB_REG_PWMIOENB)=0u;
    uint16_t source_mask[4]={0u};
    for(unsigned port=0u;port<4u;++port)matrix_rows_mask[port]=0u;
    for(unsigned row=0u;row<6u;++row) {
        NumPin pin=num_matrix_rows[row];
        if(pin.port>=4u||pin.bit>=16u)return;
        matrix_rows_mask[pin.port]|=(uint16_t)(1u<<pin.bit);
    }
    for(uint8_t ch=0u;ch<3u;++ch)for(uint8_t row=0u;row<6u;++row) {
        NumPin pin=num_rgb_sources[row][ch];
        if(pin.port>=4u||pin.bit>=16u)return;
        uint16_t bit=(uint16_t)(1u<<pin.bit);
        if((matrix_rows_mask[pin.port]&bit)||(pin.port==2u&&(SINK_BITS&bit))||
           (source_mask[pin.port]&bit))return;
        source_mask[pin.port]|=bit;
        SourceDrive *s=&sources[ch*6u+row];
        s->mode=(volatile uint32_t *)(uintptr_t)(SN32_GPIO_BASE+
                   (uint32_t)pin.port*SN32_GPIO_STRIDE+0x04u);s->on=bit;s->off=0u;
        if(pin.port==3u){if(matrix_port_source)return;matrix_port_source=s;}
    }
    if(!matrix_port_source||source_mask[0]!=SOURCE_P0_BITS||source_mask[1]!=SOURCE_P1_BITS||
       source_mask[2]||source_mask[3]!=SOURCE_P3_BITS||matrix_rows_mask[0]||matrix_rows_mask[1]||
       (matrix_rows_mask[2]&SINK_BITS))return;
    all_gates_low();
    for(unsigned port=0u;port<4u;++port) {
        uint16_t input=(uint16_t)(matrix_rows_mask[port]|(port==2u?SINK_BITS:0u));
        /* First clamp LOW, then release into Hi-Z without weak pull-ups. */
        GPIO_MODE(port)=(uint16_t)((GPIO_MODE(port)&~(uint32_t)input)|source_mask[port]);
        GPIO_CFG(port)=inactive_cfg(GPIO_CFG(port),(uint16_t)(input|source_mask[port]));
        GPIO_MODE(port)&=~(uint32_t)source_mask[port];
        sink_frames.native.led_mode[port]=(uint16_t)GPIO_MODE(port);
    }
    for(unsigned i=0u;i<18u;++i) {
        SourceDrive *s=&sources[i];uint16_t bit=s->on;
        s->off=(uint16_t)*s->mode;s->on=(uint16_t)(s->off|bit);
    }
    sink_mode_off=sink_frames.native.led_mode[2];
    /* Original GMS61EC keeps CF9..12=00/PullUp even when PWMIO is off.
     * Preserve every other CFG field. Matrix uses the same PullUp setting,
     * so no per-scan CFG switch or cached alternate configuration is needed. */
    GPIO_CFG(2u)&=~0x03fc0000u;
    sink_frames.native.saved_pfpa_bits=(uint8_t)((RGB_PFPA>>17u)&15u);
    RGB_PFPA=(RGB_PFPA&~PWM_SINK_BITS)|PWM_SINK_BITS;
    sink_frames.native.routing_owned=1u;
    /* Stock reset mode0 for every owned PWM, including warm ROM handoff. */
    RGB_TIMER(RGB_REG_PWMCTRL2)&=~PWM_SINK_MODE_BITS;
    RGB_TIMER(RGB_REG_MCTRL)=0u;RGB_TIMER(RGB_REG_MCTRL2)=0u;
    RGB_TIMER(RGB_REG_MCTRL3)=(1u<<12)|(1u<<13)|(1u<<14);
    RGB_TIMER(RGB_REG_PRE)=23u;RGB_TIMER(RGB_REG_MR24)=255u;
    RGB_TIMER(RGB_REG_IC)=0x01ffffffu;SN32_NVIC_ICPR=RGB_IRQ_MASK;
    *(volatile uint8_t *)(uintptr_t)0xe000e410u=0xc0u;
    initialized=1u;drive_next_slot();SN32_NVIC_ISER=RGB_IRQ_MASK;
}
void num_platform_rgb_present(const uint8_t frame[21][3]) {
    if(!frame)return;
    uint8_t was_initialized=initialized,back=0u;
    if(was_initialized) {
        SN32_NVIC_ICER=RGB_IRQ_MASK;
        __asm volatile("dsb\nisb" ::: "memory");
        pending_valid=0u;back=(uint8_t)(front_bank^1u);
        __asm volatile("dmb" ::: "memory");
        if(!paused)SN32_NVIC_ISER=RGB_IRQ_MASK;
    }
    uint8_t lock=num_usb_numlock_valid()?num_usb_numlock_on():indicator_fallback;
    /* Switch, USB ownership and brightness only change in the foreground. */
    uint8_t level=num_rgb_output_level();
    for(uint8_t ch=0u;ch<3u;++ch)for(uint8_t row=0u;row<6u;++row) {
        uint16_t *out=sink_frames.native.plane[back][ch][row];
        for(uint8_t col=0u;col<4u;++col) {
            out[col]=num_rgb_scale_output(num_rgb_scan_component(frame,row,col,ch,lock),level);
        }
        /* Columns 4..20 are zeroed by startup and never have a writer. */
    }
    __asm volatile("dmb" ::: "memory");
    if(!was_initialized)initialize_driver();
    else{pending_bank=back;__asm volatile("dmb" ::: "memory");pending_valid=1u;}
}
void CT16B1_IRQHandler(void) {
    if(!initialized)return;
    /* Native GMS623A does not require RIS24 after STOP to service this IRQ.
     * Only MR24IE is enabled. Acknowledge the OLD period before new CEN. */
    RGB_TIMER(RGB_REG_IC)=0x01ffffffu;
    if(!paused)drive_next_slot();
}
void num_rgb_matrix_begin(void) {
    if(!initialized)return;
    SN32_NVIC_ICER=RGB_IRQ_MASK;
    __asm volatile("dsb\nisb" ::: "memory");
    RGB_TIMER(RGB_REG_TMRCTRL)=0u;paused=1u;restore_matrix();
}
void num_rgb_matrix_end(void) {
    if(!initialized)return;
    uint8_t key=num_keys_numlock_down();
    if(num_usb_numlock_valid())indicator_fallback=num_usb_numlock_on();
    else if(key&&!previous_num_key)indicator_fallback^=1u;
    previous_num_key=key;enter_led_mode();
    /* Live NUM22: STOP left TC=MR24=255 with RIS24 clear. Restarting that
     * terminal count without CRST immediately stops again. Preserve partial
     * pulses, but fully rearm either documented or observed period endings. */
    uint8_t ended=(uint8_t)(((RGB_TIMER(RGB_REG_RIS)&RGB_PERIOD_FLAG)!=0u)||
                            RGB_TIMER(RGB_REG_TC)>=255u);
    if(ended)RGB_TIMER(RGB_REG_IC)=0x01ffffffu;
    SN32_NVIC_ICPR=RGB_IRQ_MASK;paused=0u;
    if(ended)drive_next_slot();
    else {
        /* Keep the paused bank, row and TC/PC/MR/PWM phase. Restore outputs
         * and CEN before raising the source, as in the factory slot start. */
        RGB_TIMER(RGB_REG_PWMIOENB)=PWM_SINK_BITS;
        RGB_TIMER(RGB_REG_PWMENB)=PWM_SINK_BITS;
        RGB_TIMER(RGB_REG_TMRCTRL)=1u;
        enable_active_source();
    }
    SN32_NVIC_ISER=RGB_IRQ_MASK;
}
void num_rgb_shutdown(void) {
    if(!initialized)return;
    SN32_NVIC_ICER=RGB_IRQ_MASK;
    __asm volatile("dsb\nisb" ::: "memory");
    RGB_TIMER(RGB_REG_TMRCTRL)=0u;RGB_TIMER(RGB_REG_MCTRL3)=0u;
    source_off();release_pwm_routing();restore_matrix();
    RGB_TIMER(RGB_REG_IC)=0x01ffffffu;SN32_NVIC_ICPR=RGB_IRQ_MASK;
    SN32_SYS1_AHBCLKEN&=~(1u<<7);initialized=paused=0u;
}
uint8_t num_platform_rgb_indicator(void) {
    return num_usb_numlock_valid()?num_usb_numlock_on():indicator_fallback;
}
static uint8_t numlock_pulses(uint8_t bank,uint8_t channel) {
    if(bank>1u||channel>2u)return 255u;
    /* Schema1 retains0..31 planned-duty units for old readers. These are
     * normalized8-bit hardware duties, not counted pulses or measurements. */
    return num_rgb_level32((uint8_t)sink_frames.native.plane[bank][channel][1u][0]);
}
static void diagnostic_word(uint8_t *out,uint32_t value) {
    for(unsigned i=0u;i<4u;++i)out[i]=(uint8_t)(value>>(8u*i));
}
void num_platform_rgb_timer_snapshot(uint8_t out[52]) {
    /* Manual observation only. Do not stop/reset the timer or clear flags. */
    for(unsigned i=0u;i<52u;++i)out[i]=0u;
    const uint32_t irq_enabled=SN32_NVIC_ISER&RGB_IRQ_MASK;
    SN32_NVIC_ICER=RGB_IRQ_MASK;
    __asm volatile("dsb\nisb" ::: "memory");
    const uint32_t clocks=SN32_SYS1_AHBCLKEN;
    out[0]=initialized;out[1]=paused;out[2]=scan_slot;
    if(initialized&&(clocks&(1u<<7))) {
        diagnostic_word(out+4u,RGB_TIMER(RGB_REG_TMRCTRL));
        diagnostic_word(out+8u,RGB_TIMER(RGB_REG_TC));
        diagnostic_word(out+12u,RGB_TIMER(0x0cu));
        diagnostic_word(out+16u,RGB_TIMER(RGB_REG_PRE));
        diagnostic_word(out+20u,RGB_TIMER(RGB_REG_MCTRL3));
        diagnostic_word(out+24u,RGB_TIMER(RGB_REG_MR24));
        diagnostic_word(out+28u,RGB_TIMER(RGB_REG_RIS));
        diagnostic_word(out+32u,RGB_TIMER(RGB_REG_PWMENB));
        diagnostic_word(out+36u,RGB_TIMER(RGB_REG_PWMIOENB));
        diagnostic_word(out+40u,RGB_TIMER(RGB_REG_PWMCTRL2));
    }
    diagnostic_word(out+44u,clocks);
    diagnostic_word(out+48u,RGB_PFPA);
    if(irq_enabled&&!paused)SN32_NVIC_ISER=RGB_IRQ_MASK;
}
void num_platform_rgb_diagnostic(uint8_t out[48]) {
    for(unsigned i=0u;i<48u;++i)out[i]=0u;
    /* Manual read request only: snapshot the software cursor and GPIO under
     * the existing RGB IRQ mask. Preserve an already-disabled/paused IRQ. */
    const uint32_t irq_enabled=SN32_NVIC_ISER&RGB_IRQ_MASK;
    SN32_NVIC_ICER=RGB_IRQ_MASK;
    __asm volatile("dsb\nisb" ::: "memory");
    const uint8_t front=front_bank,pending=pending_valid,back=pending_bank;
    const uint8_t ready=initialized;
    out[0]=ready;out[1]=paused;out[2]=front;out[3]=pending;
    out[4]=num_usb_numlock_valid();out[5]=num_usb_numlock_on();
    out[6]=indicator_fallback;out[7]=num_platform_rgb_indicator();
    /* Unchanged payload:14 is the NEXT source slot; legacy phase15 stays0.
     * Neither is a measured waveform or the source active at this read. */
    out[14]=scan_slot;out[15]=pwm_phase;
    if(ready)diagnostic_word(out+16,RGB_TIMER(RGB_REG_PWMIOENB));
    diagnostic_word(out+20,SN32_REG32(SN32_GPIO_BASE));
    diagnostic_word(out+24,SN32_REG32(SN32_GPIO_BASE+SN32_GPIO_STRIDE));
    diagnostic_word(out+28,SN32_REG32(SN32_GPIO_BASE+2u*SN32_GPIO_STRIDE));
    for(unsigned port=0u;port<4u;++port)
        diagnostic_word(out+32u+port*4u,SN32_REG32(SN32_GPIO_BASE+port*SN32_GPIO_STRIDE+0x04u));
    if(irq_enabled&&!paused)SN32_NVIC_ISER=RGB_IRQ_MASK;
    /* Both prepared banks remain immutable in this foreground USB callback.
     * Normalize outside the mask; these are planned duties, not measurements. */
    for(uint8_t channel=0u;channel<3u;++channel) {
        out[8u+channel]=ready?numlock_pulses(front,channel):255u;
        out[11u+channel]=ready&&pending?numlock_pulses(back,channel):255u;
    }
}
/* One read on explicit op09/mode1 only. The original48-byte snapshot above
 * and its IRQ ownership remain unchanged; no background GPIO sampling. */
uint32_t num_platform_gpio3_data(void) {
    return SN32_REG32(SN32_GPIO_BASE+3u*SN32_GPIO_STRIDE);
}
void num_platform_signal_snapshot(uint8_t out[40]) {
    /* The foreground query cannot interleave with matrix scanning. Stop only
     * RGB IRQ writes while reading the fixed GPIO register set; do not change
     * any GPIO/timer setting or an already-disabled/paused IRQ owner. */
    const uint32_t irq_enabled=SN32_NVIC_ISER&RGB_IRQ_MASK;
    SN32_NVIC_ICER=RGB_IRQ_MASK;
    __asm volatile("dsb\nisb" ::: "memory");
    for(unsigned port=0u;port<4u;++port) {
        diagnostic_word(out+port*4u,SN32_REG32(SN32_GPIO_BASE+port*SN32_GPIO_STRIDE));
        diagnostic_word(out+16u+port*4u,SN32_REG32(SN32_GPIO_BASE+port*SN32_GPIO_STRIDE+0x04u));
    }
    diagnostic_word(out+32,SN32_REG32(SN32_GPIO_BASE+3u*SN32_GPIO_STRIDE+0x08u));
    diagnostic_word(out+36,SN32_REG32(SN32_SYS0_BASE+0x20u));
    if(irq_enabled&&!paused)SN32_NVIC_ISER=RGB_IRQ_MASK;
}
#endif
