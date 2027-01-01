/* Decodes the access units of an MP4 file with Fraunhofer's FDK AAC decoder, one decode call per unit, the peak limiter off, and writes its 16-bit PCM, interleaved and little-endian, to a file,
   for the third-decoder cross-check (third_decoders.py; Extended HE-AAC, which the loop of fdk_pcm.c does not decode). The units and the configuration come from unit_list.py's flat form;
   only the library's public header and its calls are used (a black box). usage: fdk_third_pcm file.m4a units.tsv out.pcm */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "fdk-aac/aacdecoder_lib.h"

static int hex(const char *text, unsigned char *out, int max) {
    int n = 0;
    while (text[0] && text[1] && n < max) {
        char pair[3] = {text[0], text[1], 0};
        out[n++] = (unsigned char)strtol(pair, NULL, 16);
        text += 2;
    }
    return n;
}

int main(int argc, char **argv) {
    if (argc != 4) {
        fprintf(stderr, "usage: fdk_third_pcm file.m4a units.tsv out.pcm\n");
        return 2;
    }
    FILE *file = fopen(argv[1], "rb");
    if (!file) {
        perror(argv[1]);
        return 2;
    }
    fseek(file, 0, SEEK_END);
    long length = ftell(file);
    fseek(file, 0, SEEK_SET);
    unsigned char *data = malloc(length);
    if (!data) {
        return 2;
    }
    if (fread(data, 1, length, file) != (size_t)length) {
        return 2;
    }
    fclose(file);
    unsigned char config[4096];
    int config_length = 0;
    long offsets[100000], sizes[100000];
    int count = 0;
    FILE *tsv = fopen(argv[2], "r");
    char line[16384];
    while (tsv && fgets(line, sizeof line, tsv)) {
        long offset, declared, received;
        if (line[0] == 'U' && sscanf(line, "U %ld %ld %ld", &offset, &declared, &received) == 3 && count < 100000) {
            offsets[count] = offset;
            sizes[count++] = received;
        } else if (line[0] == 'C') {
            line[strcspn(line, "\r\n")] = 0;
            config_length = hex(line + 2, config, sizeof config);
        }
    }
    HANDLE_AACDECODER decoder = aacDecoder_Open(TT_MP4_RAW, 1);
    UCHAR *c[1] = {config};
    UINT l[1] = {(UINT)config_length};
    if (aacDecoder_ConfigRaw(decoder, c, l) != AAC_DEC_OK) {
        return 3;
    }
    aacDecoder_SetParam(decoder, AAC_PCM_LIMITER_ENABLE, 0);
    aacDecoder_SetParam(decoder, AAC_DRC_REFERENCE_LEVEL, -1); /* no loudness normalization: the library normalizes to -24 dBFS by default */
    FILE *out = fopen(argv[3], "wb");
    if (!out) {
        perror(argv[3]);
        return 2;
    }
    static INT_PCM pcm[8 * 8192];
    int written = 0, failed = 0, first_error = 0;
    for (int i = 0; i < count; i++) {
        UCHAR *position = data + offsets[i];
        UINT size = (UINT)sizes[i], valid = size;
        aacDecoder_Fill(decoder, &position, &size, &valid);
        AAC_DECODER_ERROR error = aacDecoder_DecodeFrame(decoder, pcm, sizeof pcm / sizeof pcm[0], 0);
        if (error == AAC_DEC_OK) {
            CStreamInfo *info = aacDecoder_GetStreamInfo(decoder);
            fwrite(pcm, sizeof(INT_PCM), (size_t)info->frameSize * info->numChannels, out);
            written++;
        } else {
            failed++;
            if (!first_error) {
                first_error = (int)error;
            }
        }
    }
    CStreamInfo *info = aacDecoder_GetStreamInfo(decoder);
    printf("{\"rate\":%d,\"channels\":%d,\"frameSize\":%d,\"outputDelay\":%u,\"units\":%d,\"frames\":%d,\"failedUnits\":%d,\"firstError\":\"0x%04X\"}\n", info->sampleRate, info->numChannels, info->frameSize, info->outputDelay, count, written, failed, first_error);
    fclose(out);
    aacDecoder_Close(decoder);
    return 0;
}
