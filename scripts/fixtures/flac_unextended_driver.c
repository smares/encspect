/* A client of libFLAC's encoder API that breaks its contract on purpose: stream_encoder.h says the samples passed to
 * FLAC__stream_encoder_process_interleaved() are signed integers in the range of the stream's bit depth, and this program passes the samples of its input
 * as unsigned values, zero-extended to 32 bits (-364 at 24 bits goes in as 0x00FFFE94). Everything else is the library's, so the file is what the
 * release writes for such a client. Used by make_external_flac_fixtures.py with libFLAC 1.2.1, built by flac_tool.py.
 *
 *   flac_unextended_driver OUT.flac BITS CHANNELS RATE LEVEL TOTAL < input   (input: little-endian samples of BITS/8 bytes, interleaved)
 */
#include <stdio.h>
#include <stdlib.h>
#include "FLAC/stream_encoder.h"

int main(int argc, char **argv)
{
    if (argc != 7) {
        fprintf(stderr, "usage: %s OUT.flac BITS CHANNELS RATE LEVEL TOTAL < input\n", argv[0]);
        return 2;
    }
    unsigned bits = atoi(argv[2]), channels = atoi(argv[3]), rate = atoi(argv[4]), level = atoi(argv[5]);
    unsigned long total = strtoul(argv[6], NULL, 10);
    unsigned width = bits / 8;
    FLAC__int32 *buffer = malloc(sizeof(FLAC__int32) * channels * total);
    unsigned char *raw = malloc((size_t)width * channels * total);
    if (!buffer || !raw || fread(raw, width * channels, total, stdin) != total) {
        fprintf(stderr, "cannot read the input\n");
        return 1;
    }
    for (unsigned long i = 0; i < channels * total; i++) {
        FLAC__uint32 v = 0;
        for (unsigned b = 0; b < width; b++)
            v |= (FLAC__uint32)raw[i * width + b] << (8 * b);
        buffer[i] = (FLAC__int32)v; /* not sign-extended */
    }
    FLAC__StreamEncoder *encoder = FLAC__stream_encoder_new();
    FLAC__stream_encoder_set_verify(encoder, false);
    FLAC__stream_encoder_set_compression_level(encoder, level);
    FLAC__stream_encoder_set_channels(encoder, channels);
    FLAC__stream_encoder_set_bits_per_sample(encoder, bits);
    FLAC__stream_encoder_set_sample_rate(encoder, rate);
    FLAC__stream_encoder_set_total_samples_estimate(encoder, total);
    if (FLAC__stream_encoder_init_file(encoder, argv[1], NULL, NULL) != FLAC__STREAM_ENCODER_INIT_STATUS_OK ||
        !FLAC__stream_encoder_process_interleaved(encoder, buffer, total) || !FLAC__stream_encoder_finish(encoder)) {
        fprintf(stderr, "encoding failed\n");
        return 1;
    }
    FLAC__stream_encoder_delete(encoder);
    return 0;
}
