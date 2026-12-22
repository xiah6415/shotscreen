#include "GleanWebP.h"
#include <webp/mux.h>
#include <webp/encode.h>
#include <stdio.h>

void *GleanWebPCreate(int width, int height) {
    WebPAnimEncoderOptions options;
    if (!WebPAnimEncoderOptionsInit(&options)) return NULL;
    options.anim_params.loop_count = 0;
    return WebPAnimEncoderNew(width, height, &options);
}
int GleanWebPAdd(void *encoder, const uint8_t *rgba, int width, int height, int stride, int timestamp) {
    WebPPicture picture;
    WebPConfig config;
    if (!WebPPictureInit(&picture) || !WebPConfigInit(&config)) return 0;
    picture.use_argb = 1;
    picture.width = width;
    picture.height = height;
    config.quality = 80;
    config.method = 4;
    int ok = WebPPictureImportRGBA(&picture, rgba, stride) &&
        WebPAnimEncoderAdd(encoder, &picture, timestamp, &config);
    WebPPictureFree(&picture);
    return ok;
}
int GleanWebPFinish(void *encoder, int timestamp, const char *path) {
    WebPData data;
    WebPDataInit(&data);
    if (!WebPAnimEncoderAdd(encoder, NULL, timestamp, NULL) ||
        !WebPAnimEncoderAssemble(encoder, &data)) { WebPDataClear(&data); return 0; }
    FILE *file = fopen(path, "wb");
    int ok = 0;
    if (file) {
        ok = fwrite(data.bytes, 1, data.size, file) == data.size;
        if (fclose(file) != 0) ok = 0;
    }
    WebPDataClear(&data);
    return ok;
}
void GleanWebPDelete(void *encoder) { if (encoder) WebPAnimEncoderDelete(encoder); }
