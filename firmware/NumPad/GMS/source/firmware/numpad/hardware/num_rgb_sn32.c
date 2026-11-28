#include <stdint.h>
#define RGB_PWM_STEPS 31u /* Preserve the accepted 2232-byte reservation. */
#ifndef MEDVED_PWM_PLAN_ONLY
#include "sn32f248b.h"
#include "../rgb.h"
#include "../num_keys.h"
#include "../num_usb.h"

/* GMS stock 623A/503C native CT16B1 core, not the old GMS0.1 software PDM.
 * Source GPIOs remain outputs LOW when inactive, exactly as GPIO61D0/4FDE;
 * selected columns scan HIGH and all six row pins remain NoPull inputs.
 * The existing foreground matrix call pauses/resumes this same timer. No
 * additional timer, main-loop call, colour gain or per-IRQ pixel conversion. */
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
#define GPIO_SET(port) SN32_REG32(SN32_GPIO_BASE+(uint32_t)(port)*SN32_GPIO_STRIDE+0x24u)
#define GPIO_CLEAR(port) SN32_REG32(SN32_GPIO_BASE+(uint32_t)(port)*SN32_GPIO_STRIDE+0x28u)
typedef struct { volatile uint32_t *gpio; uint16_t bit; } SourceDrive;
_Static_assert(sizeof(SourceDrive)==8u,"Keep the source descriptor footprint");
static SourceDrive sources[18];
typedef union {
    uint16_t reserved[2][RGB_PWM_STEPS][18];
    struct {
        uint16_t plane[2][3][6][21];
        uint8_t saved_pfpa_bits,routing_owned;
    } native;
} SinkFrames;
_Static_assert(sizeof(SinkFrames)==2232u,"Keep the accepted PWM workspace reservation");
_Static_assert(_Alignof(SinkFrames)==_Alignof(uint16_t),"Keep PWM workspace alignment");
static SinkFrames sink_frames __attribute__((used));
static volatile uint8_t front_bank,pending_bank,pending_valid,initialized,paused;
static uint8_t scan_slot,pwm_phase,indicator_fallback,previous_num_key;
static const SourceDrive *active_source;
static uint16_t active_slot;

static void all_gates_low(void) {
    /* Original4FDE also clears the P2.15 input latch; never drive it. */
    GPIO_CLEAR(0u)=SOURCE_P0_BITS;GPIO_CLEAR(1u)=SOURCE_P1_BITS;
    GPIO_CLEAR(2u)=0x8000u;GPIO_CLEAR(3u)=SOURCE_P3_BITS;
}
static void source_off(void) {
    if(active_source)*(active_source->gpio+10u)=active_source->bit;
}
static const uint16_t *native_row(uint8_t bank,uint8_t slot) {
    if(slot<6u)return sink_frames.native.plane[bank][0u][slot];
    if(slot<12u)return sink_frames.native.plane[bank][1u][slot-6u];
    return sink_frames.native.plane[bank][2u][slot-12u];
}
static void enable_active_source(void) {
    const uint16_t *row=native_row(front_bank,(uint8_t)active_slot);
    for(unsigned col=0u;col<4u;++col)if(row[col]) {
        *(active_source->gpio+9u)=active_source->bit;return;
    }
}
static void timer_reset_stopped(void) {
    RGB_TIMER(RGB_REG_TMRCTRL)=2u;
    __asm volatile("dsb" ::: "memory");
    while(RGB_TIMER(RGB_REG_TMRCTRL)&2u) { }
}
static void zero_native_matches(void) {
    /* Original625E: MR0..14, MR16..21, TC=0. */
    for(unsigned offset=0x20u;offset<=0x58u;offset+=4u)RGB_TIMER(offset)=0u;
    for(unsigned offset=0x60u;offset<=0x74u;offset+=4u)RGB_TIMER(offset)=0u;
    RGB_TIMER(RGB_REG_TC)=0u;
}
static void load_native_matches(const uint16_t *row) {
    /* Original4D08..4D54 register order. Only four real sinks have duties.
     * Unused matches still receive zero in the original order. */
    RGB_TIMER(0x70u)=row[0]; RGB_TIMER(0x6cu)=row[1];
    RGB_TIMER(0x68u)=row[2]; RGB_TIMER(0x64u)=row[3];
    RGB_TIMER(0x60u)=0u; RGB_TIMER(0x5cu)=0u;
    RGB_TIMER(0x58u)=0u; RGB_TIMER(0x54u)=0u;
    RGB_TIMER(0x50u)=0u; RGB_TIMER(0x4cu)=0u;
    RGB_TIMER(0x48u)=0u; RGB_TIMER(0x44u)=0u;
    RGB_TIMER(0x40u)=0u; RGB_TIMER(0x7cu)=0u;
    RGB_TIMER(0x3cu)=0u; RGB_TIMER(0x30u)=0u;
    RGB_TIMER(0x2cu)=0u; RGB_TIMER(0x24u)=0u;
}
static void release_pwm_routing(void) {
    RGB_TIMER(RGB_REG_PWMENB)=0u;RGB_TIMER(RGB_REG_PWMIOENB)=0u;
    if(sink_frames.native.routing_owned) {
        RGB_PFPA=(RGB_PFPA&~PWM_SINK_BITS)|((uint32_t)sink_frames.native.saved_pfpa_bits<<17u);
        sink_frames.native.routing_owned=0u;
    }
}
static void enter_led_mode(void) {
    /* Original37F0 releases column GPIO before native PWM owns the pins. */
    GPIO_MODE(2u)&=~SINK_BITS;
}
static void restore_matrix(void) {
    source_off();RGB_TIMER(RGB_REG_PWMIOENB)=0u;RGB_TIMER(RGB_REG_PWMENB)=0u;
    GPIO_CLEAR(2u)=SINK_BITS;GPIO_MODE(2u)|=SINK_BITS;
    /* Row inputs stay CFG2/NoPull throughout; RGB never drives them. */
}
static void drive_next_slot(void) {
    /* Original503C: blank, zero matches, disable EN/IO, release columns. */
    all_gates_low();zero_native_matches();
    RGB_TIMER(RGB_REG_PWMENB)=0u;RGB_TIMER(RGB_REG_PWMIOENB)=0u;enter_led_mode();
    if(!scan_slot&&pending_valid){front_bank=pending_bank;pending_valid=0u;}
    active_slot=scan_slot;active_source=&sources[scan_slot];
    /* Original500E: stop/load new MR/CRST/wait/CEN, then6254 IO/EN;
     * original4D58 sets the selected positive source afterwards. */
    RGB_TIMER(RGB_REG_TMRCTRL)=0u;
    load_native_matches(native_row(front_bank,scan_slot));timer_reset_stopped();
    RGB_TIMER(RGB_REG_TMRCTRL)=1u;
    RGB_TIMER(RGB_REG_PWMIOENB)=PWM_SINK_BITS;RGB_TIMER(RGB_REG_PWMENB)=PWM_SINK_BITS;
    enable_active_source();if(++scan_slot>=18u)scan_slot=0u;
}
static void initialize_driver(void) {
    scan_slot=pwm_phase=paused=front_bank=pending_valid=0u;
    indicator_fallback=previous_num_key=0u;active_source=0;active_slot=0u;
    SN32_NVIC_ICER=RGB_IRQ_MASK;
    SN32_SYS1_AHBCLKEN|=1u<<7;RGB_TIMER(RGB_REG_TMRCTRL)=0u;
    RGB_TIMER(RGB_REG_PWMENB)=0u;RGB_TIMER(RGB_REG_PWMIOENB)=0u;
    uint16_t source_mask[4]={0u};
    for(uint8_t ch=0u;ch<3u;++ch)for(uint8_t row=0u;row<6u;++row) {
        NumPin pin=num_rgb_sources[row][ch];
        if(pin.port>=4u||pin.bit>=16u)return;
        uint16_t bit=(uint16_t)(1u<<pin.bit);
        if((pin.port==2u)||(pin.port==3u&&(bit&0x0f80u))||(source_mask[pin.port]&bit))return;
        source_mask[pin.port]|=bit;
        SourceDrive *s=&sources[ch*6u+row];
        s->gpio=(volatile uint32_t *)(uintptr_t)(SN32_GPIO_BASE+(uint32_t)pin.port*SN32_GPIO_STRIDE);
        s->bit=bit;
    }
    if(source_mask[0]!=SOURCE_P0_BITS||source_mask[1]!=SOURCE_P1_BITS||source_mask[2]||source_mask[3]!=SOURCE_P3_BITS)return;
    all_gates_low();
    /* Stock61D0 already makes exactly these sources output LOW. Keep them
     * outputs; the GAM-only Hi-Z clamps and red gain are not GMS hardware. */
    for(unsigned port=0u;port<4u;++port)GPIO_MODE(port)|=source_mask[port];
    enter_led_mode();
    sink_frames.native.saved_pfpa_bits=(uint8_t)((RGB_PFPA>>17u)&15u);
    RGB_PFPA=(RGB_PFPA&~PWM_SINK_BITS)|PWM_SINK_BITS;sink_frames.native.routing_owned=1u;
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
        SN32_NVIC_ICER=RGB_IRQ_MASK;__asm volatile("dsb\nisb" ::: "memory");
        pending_valid=0u;back=(uint8_t)(front_bank^1u);__asm volatile("dmb" ::: "memory");
        if(!paused)SN32_NVIC_ISER=RGB_IRQ_MASK;
    }
    uint8_t lock=num_usb_numlock_valid()?num_usb_numlock_on():indicator_fallback;
    const uint8_t gain=num_rgb_output_gain();
    for(uint8_t ch=0u;ch<3u;++ch)for(uint8_t row=0u;row<6u;++row) {
        uint16_t *out=sink_frames.native.plane[back][ch][row];
        for(uint8_t col=0u;col<4u;++col)
            out[col]=num_rgb_apply_gain(num_rgb_scan_component(frame,row,col,ch,lock),gain);
    }
    __asm volatile("dmb" ::: "memory");
    if(!was_initialized)initialize_driver();
    else{pending_bank=back;__asm volatile("dmb" ::: "memory");pending_valid=1u;}
}
void CT16B1_IRQHandler(void) {
    if(!initialized)return;
    /* Retain the accepted NUM ordering fix: acknowledge the OLD period
     * before the new CEN. A higher-priority USB IRQ can otherwise delay
     * this handler across the next period and its trailing IC would erase
     * that new STOP/IRQ. MR24 is the sole enabled source; no RIS gate. */
    RGB_TIMER(RGB_REG_IC)=0x01ffffffu;
    if(!paused)drive_next_slot();
}
void num_rgb_matrix_begin(void) {
    if(!initialized)return;
    SN32_NVIC_ICER=RGB_IRQ_MASK;__asm volatile("dsb\nisb" ::: "memory");
    RGB_TIMER(RGB_REG_TMRCTRL)=0u;paused=1u;restore_matrix();
}
void num_rgb_matrix_end(void) {
    if(!initialized)return;
    uint8_t key=num_keys_numlock_down();
    if(num_usb_numlock_valid())indicator_fallback=num_usb_numlock_on();
    else if(key&&!previous_num_key)indicator_fallback^=1u;
    previous_num_key=key;enter_led_mode();
    /* This foreground wrapper is required by the current input scheduler.
     * Preserve partial TC/PC/MR; a terminal STOP requires the native CRST path. */
    uint8_t ended=(uint8_t)(((RGB_TIMER(RGB_REG_RIS)&RGB_PERIOD_FLAG)!=0u)||RGB_TIMER(RGB_REG_TC)>=255u);
    if(ended)RGB_TIMER(RGB_REG_IC)=0x01ffffffu;
    SN32_NVIC_ICPR=RGB_IRQ_MASK;paused=0u;
    if(ended)drive_next_slot();
    else {
        RGB_TIMER(RGB_REG_PWMIOENB)=PWM_SINK_BITS;RGB_TIMER(RGB_REG_PWMENB)=PWM_SINK_BITS;
        enable_active_source();RGB_TIMER(RGB_REG_TMRCTRL)=1u;
    }
    SN32_NVIC_ISER=RGB_IRQ_MASK;
}
void num_rgb_shutdown(void) {
    if(!initialized)return;
    SN32_NVIC_ICER=RGB_IRQ_MASK;__asm volatile("dsb\nisb" ::: "memory");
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
