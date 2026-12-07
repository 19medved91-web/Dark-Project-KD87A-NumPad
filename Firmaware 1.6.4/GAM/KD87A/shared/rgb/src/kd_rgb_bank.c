#include "kd_rgb_output.h"
/* Inverse of the approved85-key physical addresses; 255 is unconnected. */
const uint8_t kd_rgb_bank_keys[6][19]={
 {0,255,1,2,3,4,5,6,7,8,9,10,11,12,13,255,255,255,255},
 {14,15,16,17,18,19,20,21,22,23,24,25,26,27,28,29,30,255,255},
 {31,32,33,34,35,36,37,38,39,40,41,42,43,44,45,46,47,255,255},
 {48,49,50,51,52,53,54,55,56,57,58,59,255,60,255,255,255,255,255},
 {61,255,62,63,64,65,66,67,68,69,70,71,255,72,255,73,255,255,255},
 {74,75,76,255,255,255,77,255,255,255,78,79,80,81,82,83,84,255,255},
};
md_color kd_rgb_effective_color(md_lamp_color c){
 return (md_color){(uint8_t)(md_div255((unsigned)c.r*c.intensity)),
                   (uint8_t)(md_div255((unsigned)c.g*c.intensity)),
                   (uint8_t)(md_div255((unsigned)c.b*c.intensity))};
}
md_color kd_rgb_indicator_color(md_color c){
 unsigned hi=c.r>c.g?c.r:c.g;if(c.b>hi)hi=c.b;
 unsigned lo=c.r<c.g?c.r:c.g;if(c.b<lo)lo=c.b;
 if(hi==lo)return (md_color){(uint8_t)hi,(uint8_t)(hi/2u),0};
 unsigned low=lo>hi/4u?hi/4u:lo;
 /* Integer opposite hue; a minimum chroma keeps pastel indicators readable.
    Exact maximum=hi, so fade-to-black and all six brightness levels survive. */
 unsigned span=hi-lo,gain=hi-low;
 return (md_color){(uint8_t)(low+(hi-c.r)*gain/span),
                   (uint8_t)(low+(hi-c.g)*gain/span),
                   (uint8_t)(low+(hi-c.b)*gain/span)};
}
static uint8_t indicator_component(md_color c,uint8_t channel){
 unsigned hi=c.r>c.g?c.r:c.g;if(c.b>hi)hi=c.b;
 unsigned lo=c.r<c.g?c.r:c.g;if(c.b<lo)lo=c.b;
 if(hi==lo)return (uint8_t)(channel==0?hi:channel==1?hi/2u:0u);
 unsigned low=lo>hi/4u?hi/4u:lo,value=channel==0?c.r:channel==1?c.g:c.b;
 return (uint8_t)(low+(hi-value)*(hi-low)/(hi-lo));
}
static md_result bank_duties(const uint8_t *colors,size_t stride,size_t count,const uint8_t *mask,
                            uint8_t channel,uint8_t bank,uint8_t out[19]){
 if(!colors||!out||count!=KD_RGB_LAYOUT_COUNT||channel>=3u||bank>=6u)return MD_RANGE;
 for(unsigned pin=0;pin<19u;pin++){
  unsigned i=kd_rgb_bank_keys[bank][pin];md_color c={0};
  if(i<KD_RGB_LAYOUT_COUNT){
   const uint8_t *v=colors+i*stride;c=(md_color){v[0],v[1],v[2]};
   if(mask&&(mask[i/8u]&(1u<<(i%8u)))){out[pin]=indicator_component(c,channel);continue;}
  }
  out[pin]=channel==0?c.r:channel==1?c.g:c.b;
 }
 return MD_OK;
}
md_result kd_rgb_bank_duties_marked(const md_color *colors,size_t count,const uint8_t *mask,
                                   uint8_t channel,uint8_t bank,uint8_t out[19]){
 return bank_duties((const uint8_t *)colors,sizeof(*colors),count,mask,channel,bank,out);
}
md_result kd_rgb_lamp_bank_duties_marked(const md_lamp_color *colors,size_t count,const uint8_t *mask,
                                        uint8_t channel,uint8_t bank,uint8_t out[19]){
 return bank_duties((const uint8_t *)colors,sizeof(*colors),count,mask,channel,bank,out);
}
md_result kd_rgb_bank_duties(const md_color *colors,size_t count,uint8_t channel,
                            uint8_t bank,uint8_t out[19]){
 return kd_rgb_bank_duties_marked(colors,count,NULL,channel,bank,out);
}
