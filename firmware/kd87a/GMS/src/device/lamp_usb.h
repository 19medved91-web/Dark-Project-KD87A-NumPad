#ifndef BETA_LAMP_USB_H
#define BETA_LAMP_USB_H

void beta_lamp_usb_reset(void);
void beta_lamp_usb_new_setup(void);
unsigned beta_lamp_descriptor_request(void);
unsigned beta_lamp_standard_request(void);
unsigned beta_lamp_class_request(void);
unsigned beta_lamp_out_complete(void);

#endif
