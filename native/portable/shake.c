/* Reuse the vendored RHash Keccak implementation without changing its public API.
   Both fixed SHAKE outputs fit in one rate block. This TU replaces sha3.c. */
#include "sha3.c"
void wz_shake_init(void *p,unsigned strength) { rhash_keccak_init(p,strength); }
/* SHAKE128 absorbs 21 words, beyond the fixed SHA-3 rates handled by RHash. */
static void absorb(sha3_ctx *ctx) {
    for (unsigned i=0; i<ctx->block_size/8; ++i)
        ctx->hash[i] ^= le2me_64(ctx->message[i]);
    rhash_sha3_permutation(ctx->hash);
    ctx->rest=0;
}
void wz_shake_update(void *p,const unsigned char *data,unsigned size) {
    sha3_ctx *ctx=p;
    while (size) {
        unsigned n=ctx->block_size-ctx->rest;
        if (n>size) n=size;
        memcpy((unsigned char*)ctx->message+ctx->rest,data,n);
        ctx->rest+=n; data+=n; size-=n;
        if (ctx->rest==ctx->block_size) absorb(ctx);
    }
}
void wz_shake_final(void *p,unsigned char *out,unsigned length) {
    sha3_ctx *ctx=p;
    unsigned char *block=(unsigned char*)ctx->message;
    memset(block+ctx->rest,0,ctx->block_size-ctx->rest);
    block[ctx->rest]=0x1f;
    block[ctx->block_size-1]|=0x80;
    absorb(ctx);
    me64_to_le_str(out,ctx->hash,length);
}
