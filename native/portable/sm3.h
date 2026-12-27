/* Streaming port of PC/ChecksumManagedAlgorithms.cs, Sm3Accumulator. */
#include <stdint.h>
#include <string.h>
typedef struct { uint32_t h[8]; uint64_t bytes; uint8_t block[64]; } wz_sm3;
static uint32_t wz_rol(uint32_t x, unsigned n) {
    return (x << (n & 31)) | (x >> ((32 - n) & 31));
}
static void wz_sm3_block(wz_sm3 *ctx, const uint8_t *p) {
    uint32_t w[68], v[8];
    memcpy(v, ctx->h, sizeof(v));
    for (unsigned i=0; i<16; i++,p+=4)
        w[i] = ((uint32_t)p[0]<<24) | (p[1]<<16) | (p[2]<<8) | p[3];
    for (unsigned i=16; i<68; i++) {
        uint32_t x=w[i-16]^w[i-9]^wz_rol(w[i-3],15);
        w[i]=x^wz_rol(x,15)^wz_rol(x,23)^wz_rol(w[i-13],7)^w[i-6];
    }
    for (unsigned j=0; j<64; j++) {
        uint32_t a=v[0], b=v[1], c=v[2], e=v[4], f=v[5], g=v[6];
        uint32_t t = j<16 ? 0x79cc4519u : 0x7a879d8au;
        uint32_t a12=wz_rol(a,12), s1=wz_rol(a12+e+wz_rol(t,j),7);
        uint32_t ff = j<16 ? a^b^c : (a&b)|(a&c)|(b&c);
        uint32_t gg = j<16 ? e^f^g : (e&f)|(~e&g);
        uint32_t u=ff+v[3]+(s1^a12)+(w[j]^w[j+4]), z=gg+v[7]+s1+w[j];
        v[3]=c; v[2]=wz_rol(b,9); v[1]=a; v[0]=u;
        v[7]=g; v[6]=wz_rol(f,19); v[5]=e; v[4]=z^wz_rol(z,9)^wz_rol(z,17);
    }
    for (unsigned i=0;i<8;i++) ctx->h[i]^=v[i];
}
static void wz_sm3_update(wz_sm3 *ctx,const uint8_t *src,size_t size) {
    while (size) {
        size_t at=ctx->bytes%64, n=size<64-at?size:64-at;
        memcpy(ctx->block+at,src,n);
        ctx->bytes+=n; size-=n; src+=n;
        if (at+n==64) wz_sm3_block(ctx,ctx->block);
    }
}
static void wz_sm3_final(wz_sm3 *ctx,uint8_t *out) {
    uint8_t tail[72]={0x80};
    size_t n=64-ctx->bytes%64;
    if(n<9) n+=64;
    for(unsigned i=0;i<8;i++) tail[n-1-i]=(uint8_t)((ctx->bytes*8)>>(8*i));
    wz_sm3_update(ctx,tail,n);
    for(unsigned i=0;i<32;i++) out[i]=(uint8_t)(ctx->h[i/4]>>(24-8*(i%4)));
}
