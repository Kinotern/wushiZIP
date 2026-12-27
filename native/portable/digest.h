#pragma once
#include <stdint.h>
typedef struct context context;
void wz_init(void);
const char *wz_name(unsigned index);
context *wz_open(unsigned index, const char *name, int64_t length);
int wz_update(context *c, const unsigned char *data, int size);
int wz_final(context *c, char *output);
void wz_close(context *c);
