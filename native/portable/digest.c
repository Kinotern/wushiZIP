/* Common streaming ABI for the Apple and Android builds. IDs match PC/ChecksumService.cs. */
#include <stdlib.h>
#include <stdint.h>
#include <string.h>
#include <stdio.h>
#include "rhash.h"
#include "rhash_torrent.h"
#include "Blake2.h"
#include "../../android/android/native/7-Zip-zstd/C/Sha512.h"
#include "hashes/xxhash.h"
#define uint32_t uint32_t
#define uint64_t uint64_t
#include "hashes/md2.h"
#undef uint32_t
#undef uint64_t
#include "sm3.h"
#include "digest.h"
#ifdef _WIN32
#define API __declspec(dllexport)
#else
#define API __attribute__((visibility("default")))
#endif
void wz_shake_init(void *,unsigned);
void wz_shake_update(void *,const unsigned char *,unsigned);
void wz_shake_final(void *,unsigned char *,unsigned);
#include "sha3.h"

enum { R, SHA224T, SHA256T, B2SP, MD2, X32, X64, X3, X128, ADLER, CRC16, CRC24, SHAKE128, SHAKE256, SM3 };
static const struct method { const char *id; unsigned kind, hash; } methods[] = {
    {"SHA256",R,RHASH_SHA256}, {"SHA512",R,RHASH_SHA512}, {"SHA384",R,RHASH_SHA384}, {"SHA1",R,RHASH_SHA1},
    {"SHA3-224",R,RHASH_SHA3_224}, {"SHA3-256",R,RHASH_SHA3_256}, {"SHA3-384",R,RHASH_SHA3_384}, {"SHA3-512",R,RHASH_SHA3_512},
    {"SHA512-224",SHA224T,28}, {"SHA512-256",SHA256T,32}, {"BLAKE2sp",B2SP,32}, {"BLAKE3",R,RHASH_BLAKE3},
    {"MD2",MD2,16}, {"MD4",R,RHASH_MD4}, {"MD5",R,RHASH_MD5}, {"XXH32",X32,4}, {"XXH64",X64,8},
    {"XXH3-64",X3,8}, {"XXH3-128",X128,16}, {"CRC32",R,RHASH_CRC32}, {"CRC64",R,RHASH_CRC64_XZ},
    {"ADLER32",ADLER,4}, {"CRC16",CRC16,2}, {"CRC24",CRC24,3}, {"SHAKE128-256",SHAKE128,32}, {"SHAKE256-512",SHAKE256,64},
    {"SHA224",R,RHASH_SHA224}, {"TIGER",R,RHASH_TIGER}, {"TTH",R,RHASH_TTH}, {"BTIH",R,RHASH_BTIH},
    {"ED2K",R,RHASH_ED2K}, {"AICH",R,RHASH_AICH}, {"WHIRLPOOL",R,RHASH_WHIRLPOOL}, {"RIPEMD160",R,RHASH_RIPEMD160},
    {"GOST94",R,RHASH_GOST94}, {"GOST94-CRYPTOPRO",R,RHASH_GOST94_CRYPTOPRO}, {"GOST12-256",R,RHASH_GOST12_256},
    {"GOST12-512",R,RHASH_GOST12_512}, {"HAS160",R,RHASH_HAS160}, {"EDONR256",R,RHASH_EDONR256}, {"EDONR512",R,RHASH_EDONR512},
    {"CRC32C",R,RHASH_CRC32C}, {"SNEFRU128",R,RHASH_SNEFRU128}, {"SNEFRU256",R,RHASH_SNEFRU256},
    {"BLAKE2S",R,RHASH_BLAKE2S}, {"BLAKE2B",R,RHASH_BLAKE2B}, {"CRC64-ECMA",R,RHASH_CRC64_ECMA},
    {"CRC64-NVME",R,RHASH_CRC64_NVME}, {"CRC64-WE",R,RHASH_CRC64_WE}, {"CRC64-XZ",R,RHASH_CRC64_XZ},
    {"SM3",SM3,32}, {"TIGER2",R,RHASH_TIGER2}, {"EDONR224",R,RHASH_EDONR224}, {"EDONR384",R,RHASH_EDONR384}
};
#define COUNT (sizeof(methods)/sizeof(methods[0]))
struct context {
    const struct method *method;
    union { rhash r; void *xx; CSha512 sha; sha3_ctx shake; MD2_CTX md; wz_sm3 sm; uint32_t crc; } u;
    CBlake2sp *blake;
};
API const char *wz_name(unsigned i) { return i<COUNT ? methods[i].id : NULL; }
API void wz_init(void) { rhash_library_init(); z7_Black2sp_Prepare(); Sha512Prepare(); }
API void wz_close(context *c) {
    if (!c) return;
    switch(c->method->kind) {
        case R: if(c->u.r) rhash_free(c->u.r); break;
        case X32: XXH32_freeState(c->u.xx); break;
        case X64: XXH64_freeState(c->u.xx); break;
        case X3: case X128: XXH3_freeState(c->u.xx); break;
    }
    free(c);
}
API context *wz_open(unsigned index,const char *name,int64_t length) {
    if(index>=COUNT) return NULL;
    const struct method *m=&methods[index];
    context *c=calloc(1,sizeof(context)+(m->kind==B2SP ? 63+sizeof(CBlake2sp) : 0));
    if(!c) return NULL;
    c->method=m;
    switch(m->kind) {
        case R:
            c->u.r=rhash_init(m->hash);
            if(!c->u.r) goto fail;
            if(m->hash==RHASH_BTIH) {
                if(length<0 || !name || !*name || !rhash_torrent_add_file(c->u.r,name,length)) goto fail;
                rhash_torrent_set_batch_size(c->u.r,length);
            }
            break;
        case SHA224T: case SHA256T: Sha512_Init(&c->u.sha,m->hash); break;
        case B2SP:
            c->blake=(CBlake2sp*)(((uintptr_t)(c+1)+63)&~(uintptr_t)63);
            Blake2sp_Init(c->blake); break;
        case MD2: MD2_Init(&c->u.md); break;
        case X32: if(!(c->u.xx=XXH32_createState())) goto fail; XXH32_reset(c->u.xx,0); break;
        case X64: if(!(c->u.xx=XXH64_createState())) goto fail; XXH64_reset(c->u.xx,0); break;
        case X3: case X128:
            if(!(c->u.xx=XXH3_createState())) goto fail;
            if(m->kind==X3) XXH3_64bits_reset(c->u.xx); else XXH3_128bits_reset(c->u.xx);
            break;
        case SHAKE128: case SHAKE256: wz_shake_init(&c->u.shake,m->hash*4); break;
        case SM3: c->u.sm=(wz_sm3){{0x7380166F,0x4914B2B9,0x172442D7,0xDA8A0600,0xA96F30BC,0x163138AA,0xE38DEE4D,0xB0FB0E4E},0,{0}}; break;
        case ADLER: c->u.crc=1; break;
        case CRC24: c->u.crc=0xB704CE; break;
    }
    return c;
fail: wz_close(c); return NULL;
}
API int wz_update(context *c,const unsigned char *data,int size) {
    if(!c || !data || size<0) return -1;
    unsigned kind=c->method->kind;
    switch(kind) {
        case R: return rhash_update(c->u.r,data,size);
        case SHA224T: case SHA256T: Sha512_Update(&c->u.sha,data,size); break;
        case B2SP: Blake2sp_Update(c->blake,data,size); break;
        case MD2: MD2_Update(&c->u.md,data,size); break;
        case X32: return XXH32_update(c->u.xx,data,size);
        case X64: return XXH64_update(c->u.xx,data,size);
        case X3: return XXH3_64bits_update(c->u.xx,data,size);
        case X128: return XXH3_128bits_update(c->u.xx,data,size);
        case SHAKE128: case SHAKE256: wz_shake_update(&c->u.shake,data,size); break;
        case SM3: wz_sm3_update(&c->u.sm,data,size); break;
        case ADLER: {
            uint32_t a=c->u.crc&65535, b=c->u.crc>>16;
            while(size>0) {
                int n=size>5552?5552:size; size-=n;
                while(n--) { a+=*data++; b+=a; }
                a%=65521; b%=65521;
            }
            c->u.crc=(b<<16)|a; break;
        }
        case CRC16: case CRC24: {
            unsigned bits=c->method->hash*8, poly=kind==CRC16?0x1021:0x864cfb;
            uint32_t value=c->u.crc;
            while(size--) {
                value^=(uint32_t)*data++<<(bits-8);
                for(int j=0;j<8;j++) value=(value<<1)^((value&(1u<<(bits-1)))?poly:0);
            }
            c->u.crc=value&((1u<<bits)-1); break;
        }
    }
    return 0;
}
/* Caller supplies 129 bytes (the longest 512-bit hex digest plus NUL). */
API int wz_final(context *c, char *out) {
    if(!c || !out) return 0;
    unsigned char raw[64];
    unsigned len=c->method->hash;
    switch(c->method->kind) {
        case R:
            if(rhash_final(c->u.r,NULL)) return 0;
            return (int)rhash_print(out,c->u.r,len,RHPR_HEX|RHPR_UPPERCASE);
        case SHA224T: case SHA256T: Sha512_Final(&c->u.sha,raw,len); break;
        case B2SP: Blake2sp_Final(c->blake,raw); break;
        case MD2: MD2_Final(raw,&c->u.md); break;
        case X32: XXH32_canonicalFromHash((XXH32_canonical_t*)raw,XXH32_digest(c->u.xx)); break;
        case X64: XXH64_canonicalFromHash((XXH64_canonical_t*)raw,XXH64_digest(c->u.xx)); break;
        case X3: {
            /* Match the 8-byte display order of 7-Zip ZS on Windows. */
            uint64_t value=XXH3_64bits_digest(c->u.xx);
            for(unsigned i=0;i<8;i++) raw[i]=(unsigned char)(value>>(8*i));
            break;
        }
        case X128: XXH128_canonicalFromHash((XXH128_canonical_t*)raw,XXH3_128bits_digest(c->u.xx)); break;
        case SHAKE128: case SHAKE256: wz_shake_final(&c->u.shake,raw,len); break;
        case SM3: wz_sm3_final(&c->u.sm,raw); break;
        case ADLER: case CRC16: case CRC24: return snprintf(out,129,"%0*X",(int)(len*2),c->u.crc);
        default: return 0;
    }
    const char *digits="0123456789ABCDEF";
    for(unsigned i=0;i<len;i++) { out[2*i]=digits[raw[i]>>4]; out[2*i+1]=digits[raw[i]&15]; }
    out[2*len]=0;
    return 2*len;
}
