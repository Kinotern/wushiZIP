/* Use the frame APIs shipped with 7-Zip ZS. One context per stream. */
#define LZ4F_DISABLE_OBSOLETE_ENUMS
#define LZ5F_DISABLE_OBSOLETE_ENUMS
#define LIZARDF_DISABLE_OBSOLETE_ENUMS
#include "lz4/lz4frame.h"
#include "lz5/lz5frame.h"
#include "lizard/lizard_frame.h"
#include <stdlib.h>
#ifdef _WIN32
#define EXPORT __declspec(dllexport)
#else
#define EXPORT __attribute__((visibility("default")))
#endif

typedef struct {
    int codec, encoding;
    union {
#define MEMBERS(prefix) prefix##_compressionContext_t prefix##c; prefix##_decompressionContext_t prefix##d
        MEMBERS(LZ4F);
        MEMBERS(LZ5F);
        MEMBERS(LizardF);
    } u;
} frame;
#define DISPATCH(op) switch (f->codec) {case 4: op(LZ4F); break; case 5: op(LZ5F); break; case 6: op(LizardF); break; default: break;}
EXPORT void wz_frame_close(frame *f) {
    if (!f) return;
#define CLOSE(p) if (f->encoding) p##_freeCompressionContext(f->u.p##c); else p##_freeDecompressionContext(f->u.p##d)
    DISPATCH(CLOSE)
    free(f);
}
EXPORT frame *wz_frame_open(int codec, int encoding) {
    frame *f=calloc(1,sizeof(frame));
    if (!f) return NULL;
    f->codec=codec; f->encoding=encoding;
    size_t result=1;
#define OPEN(p) result=encoding ? p##_createCompressionContext(&f->u.p##c,100) : p##_createDecompressionContext(&f->u.p##d,100)
    DISPATCH(OPEN)
    if (result) { free(f); return NULL; }
    return f;
}
/* mode: 0 header, 1 body, 2 footer. Input <= 256 KiB; output has room for one pending block. */
EXPORT int wz_frame_write(frame *f,int mode,int level,const void *src,int count,void *dst,int capacity) {
    if (!f || !f->encoding || count<0 || count>262144 || capacity<0) return -1;
    size_t n=0;
#define WRITE(p) { \
    if (mode==0) { \
        p##_preferences_t prefs={0}; \
        prefs.frameInfo.blockSizeID=p##_max256KB; \
        prefs.frameInfo.blockMode=p##_blockIndependent; \
        prefs.frameInfo.contentChecksumFlag=p##_contentChecksumEnabled; \
        prefs.compressionLevel=level; \
        n=p##_compressBegin(f->u.p##c,dst,capacity,&prefs); \
    } else if (mode==1) n=p##_compressUpdate(f->u.p##c,dst,capacity,src,count,NULL); \
    else n=p##_compressEnd(f->u.p##c,dst,capacity,NULL); \
    if (p##_isError(n)) return -1; \
}
    DISPATCH(WRITE)
    return (int)n;
}
EXPORT int wz_frame_read(frame *f,const unsigned char *input,int offset,int *available,void *output,int *space) {
    if (!f || f->encoding || offset<0 || *available<0 || *space<0) return -1;
    size_t used=*available, produced=*space, hint=0;
#define READ(p) hint=p##_decompress(f->u.p##d,output,&produced,input+offset,&used,NULL); if (p##_isError(hint)) return -1
    DISPATCH(READ)
    *available=(int)used; *space=(int)produced;
    return hint ? 1 : 0;
}
