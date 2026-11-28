/* Fresh small freestanding runtime; no external library or old firmware code. */
#include "kd_runtime_support.h"
bool kd_divide_u32(uint32_t numerator,uint32_t denominator,kd_divmod32 *out){
 if(!out||!denominator)return false;
 uint32_t quotient=0,weight=1,scaled=denominator;
 /* Align without overflow, CLZ helper, 64-bit arithmetic or division. */
 while(scaled<=(numerator>>1)){scaled<<=1;weight<<=1;}
 do{
  if(numerator>=scaled){numerator-=scaled;quotient|=weight;}
  scaled>>=1;weight>>=1;
 }while(weight);
 out->quotient=quotient;out->remainder=numerator;return true;
}
bool kd_divide_i32(int32_t numerator,int32_t denominator,kd_divmod32 *out){
 if(!out||!denominator)return false;
 uint32_t n=(uint32_t)numerator,d=(uint32_t)denominator;
 bool negative_n=numerator<0,negative_d=denominator<0;
 if(negative_n)n=0u-n;if(negative_d)d=0u-d;
 kd_divmod32 result;
 if(!kd_divide_u32(n,d,&result))return false;
 if(negative_n!=negative_d)result.quotient=0u-result.quotient;
 if(negative_n)result.remainder=0u-result.remainder;
 *out=result;return true;
}
void kd_bytes_copy(void *destination,const void *source,size_t bytes){
 uint8_t *to=destination;const uint8_t *from=source;
 for(size_t i=0;i<bytes;i++)to[i]=from[i];
}
void kd_bytes_zero(void *destination,size_t bytes){
 uint8_t *to=destination;for(size_t i=0;i<bytes;i++)to[i]=0;
}
