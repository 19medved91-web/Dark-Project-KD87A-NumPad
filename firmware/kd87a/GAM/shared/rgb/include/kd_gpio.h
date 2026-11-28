#ifndef KD_GPIO_H
#define KD_GPIO_H
#include "kd_timebase.h"
#include "kd_matrix_data.h"
/* Sole owner of matrix/RGB shared pins. No writable globals. All calls require
   PRIMASK=1; the caller serializes IRQ and foreground owners. Cold boot only:
   no inherited ADC/capture/UART/SPI/EBI owner may drive these pins. */
typedef struct kd_gpio {
  const struct kd_gpio *owner;
  kd_timebase *time;
  uint32_t selected_at;
  uint8_t column,phase;
  bool ready,failed;
} kd_gpio;
enum { KD_GPIO_IDLE=0,KD_GPIO_COLUMN=1,KD_GPIO_RGB=2 };
#define KD_GPIO_SETTLE_CYCLES 480u /* 10 us at 48 MHz; requires board qualification. */
extern const md_gpio_pin kd_rgb_banks[3][6];
/* Encoded timer in upper nibble, match number in lower nibble. */
extern const uint8_t kd_rgb_pwm_routes[19],kd_rgb_led_indices[85];
md_result kd_gpio_start(kd_gpio *,kd_timebase *);
md_result kd_gpio_blank(kd_gpio *);
md_result kd_gpio_select_column(kd_gpio *,uint8_t column);
/* BUSY until the physical settling interval has elapsed. On success deselects
   this column. STALE discards a late column without failing the GPIO owner;
   an invalid timebase still fails with every RGB bank off. */
md_result kd_gpio_sample_column(kd_gpio *,uint8_t column,uint8_t *rows);
md_result kd_gpio_read_wheel(kd_gpio *,uint8_t *raw);
/* values are the 19 active-low PWM sink duties, in route-table order. Caller
   supplies a stable frame. No LCD writes and no automatic brightness scaling. */
md_result kd_gpio_show_bank(kd_gpio *,uint8_t channel,uint8_t bank,const uint8_t values[19]);
md_result kd_gpio_stop(kd_gpio *);
/* Independent stock status outputs: P1.0 Caps, P1.18 Scroll, P3.15 Win lock. */
md_result kd_gpio_status(kd_gpio *,uint8_t host_leds,bool win_lock);
#endif
