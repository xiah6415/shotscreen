#ifndef GLEAN_WEBP_H
#define GLEAN_WEBP_H
#include <stddef.h>
#include <stdint.h>
void *GleanWebPCreate(int width, int height);
int GleanWebPAdd(void *encoder, const uint8_t *rgba, int width, int height, int stride, int timestamp);
int GleanWebPFinish(void *encoder, int timestamp, const char *path);
void GleanWebPDelete(void *encoder);
#endif
