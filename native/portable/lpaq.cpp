// wushiZIP streaming adapter for Matt Mahoney's GPL lpaq1. No CLI, paths, or process-global predictor.
#include <cstdint>
#include <memory>
#include <vector>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <ctime>
#include <cmath>
#include <cctype>
#undef getc
#undef putc
namespace {
using Callback = int64_t (*)(void *, int, int, void *, int64_t);
struct ArchiveFile {
    void *state;
    Callback call;
    unsigned char bytes[65536];
    int at = 0, end = 0, padding = 0;
    int read() {
        if (at == end) {
            end = (int)call(state, 0, 0, bytes, sizeof(bytes));
            at = 0;
            if (end < 0 || end > (int)sizeof(bytes)) throw 1;
            if (!end) return -1;
        }
        return bytes[at++];
    }
    void flush() {
        if (at && call(state, 1, 0, bytes, at) != at) throw 1;
        at = 0;
    }
};
inline int getc(ArchiveFile *stream) {
    int value = stream->read();
    // Arithmetic decoding looks three bytes beyond the final range byte.
    if (value < 0 && ++stream->padding > 3) throw 1;
    return value;
}
inline void putc(int value, ArchiveFile *stream) {
    stream->bytes[stream->at++] = (unsigned char)value;
    if (stream->at == sizeof(stream->bytes)) stream->flush();
}
#define WUSHI_LPAQ
#include "../../third-party/lpaq1/lpaq1.cpp"
}

extern "C"
#ifdef _WIN32
__declspec(dllexport)
#endif
int wz_lpaq1(void *state, Callback call, int level, int64_t length) try {
    auto in = std::make_unique<ArchiveFile>();
    auto out = std::make_unique<ArchiveFile>();
    in->state = out->state = state;
    in->call = out->call = call;
    if (level >= 0) {
        if (level > 9 || length < 0 || length >= INT32_MAX) return 2;
        for (int c : {112, 81, 1, 48 + level}) putc(c, out.get());
        for (int shift = 24; shift >= 0; shift -= 8) putc((int)(length >> shift), out.get());
        auto encoder = std::make_unique<Encoder>(COMPRESS, out.get(), 1 << (20 + level));
        for (int64_t i = 0; i < length; ++i) {
            int c = in->read();
            if (c < 0) return 1;
            encoder->compress(c);
        }
        if (in->read() >= 0) return 1;
        encoder->flush();
    } else {
        if (in->read() != 'p' || in->read() != 'Q' || in->read() != 1) return 1;
        int option = in->read() - '0';
        if (option < 0 || option > 9) return 1;
        if (option > -level - 1) return 3;
        length = 0;
        for (int i = 0; i < 4; ++i) {
            int c = in->read();
            if (c < 0) return 1;
            length = length * 256 + c;
        }
        if (length >= INT32_MAX) return 2;
        auto decoder = std::make_unique<Encoder>(DECOMPRESS, in.get(), 1 << (20 + option));
        for (int64_t i = 0; i < length; ++i) putc(decoder->decompress(), out.get());
        if (in->padding != 3 || in->read() >= 0) return 1;
    }
    out->flush();
    return 0;
} catch (const std::bad_alloc &) { return 3; }
  catch (...) { return 1; }
