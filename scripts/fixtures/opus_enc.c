/*
 * Encodes a 16-bit PCM WAV file (44-byte header, as make_external_vorbis_opus_fixtures.py writes it) to an Ogg Opus file with libopus 1.5.2's encoder (BSD-3-Clause),
 * for the fixtures whose coded syntax the other encoders do not write: stereo SILK frames of 40 and 60 ms with in-band forward error correction, and the like.
 *
 *     opus_enc INPUT.wav OUTPUT.opus SERIAL application bitrate frame_ms fec bandwidth mode
 *
 *     application: voip, audio or lowdelay; frame_ms: 5, 10, 20, 40 or 60; fec: 0 or 1 (with an expected loss of 20%);
 *     bandwidth: nb, mb, wb, swb or fb (the highest the encoder may use), or auto (nothing is set); mode: auto, silk, hybrid or celt (what the encoder is forced to).
 *
 *     The tenth argument "alternate:LOW:HIGH:SECONDS" turns VBR off, sets complexity 10 and changes the bitrate between LOW and HIGH every SECONDS (the bitrate argument is replaced),
 *     which makes libopus change modes in mid-stream.
 *
 *     opus_enc INPUT.wav OUTPUT.opus SERIAL application bitrate frame_ms fec bandwidth mode ambisonics
 *
 *     The tenth argument "ambisonics" writes mapping family 3 (RFC 8486) with libopus's projection encoder: the channels of the input are an ambisonic signal in ACN order and
 *     SN3D scaling, 4, 6, 9, 11, 16 or 18 of them (orders 1 to 3, the last of each pair with the non-diegetic stereo pair); the demixing matrix and its gain go into the header.
 *
 *     The tenth argument "qext" or "dred" writes Opus HD or DRED extensions into the packet padding; it needs libopus 1.6.1 built with them.
 *
 *     cc -O1 -ffp-contract=off -o opus_enc opus_enc.c -lopus -logg -lm
 */
#include <ogg/ogg.h>
#include <opus/opus.h>
#include <opus/opus_projection.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#define OPUS_SET_FORCE_MODE_REQUEST 11002

static void put32(unsigned char *p, uint32_t v) { p[0] = v; p[1] = v >> 8; p[2] = v >> 16; p[3] = v >> 24; }

static void write_packet(ogg_stream_state *os, FILE *out, unsigned char *data, long bytes, ogg_int64_t granule, long number, int eos, int flush)
{
    ogg_packet op = {data, bytes, number == 0, eos, granule, number};
    ogg_page og;
    ogg_stream_packetin(os, &op);
    while ((flush ? ogg_stream_flush(os, &og) : ogg_stream_pageout(os, &og)) > 0)
    {
        fwrite(og.header, 1, og.header_len, out);
        fwrite(og.body, 1, og.body_len, out);
    }
}

int main(int argc, char **argv)
{
    int ambisonics = argc == 11 && !strcmp(argv[10], "ambisonics");
    int dtx = argc == 11 && !strcmp(argv[10], "dtx");
    int low = 0, high = 0;
    double every = 0;
    int alternate = argc == 11 && sscanf(argv[10], "alternate:%d:%d:%lf", &low, &high, &every) == 3;
    int extensions = argc == 11 && (!strcmp(argv[10], "qext") || !strcmp(argv[10], "dred"));
#if !defined(OPUS_SET_QEXT) || !defined(OPUS_SET_DRED_DURATION)
    if (extensions) return 2;
#endif
    if (argc != 10 && !ambisonics && !dtx && !alternate && !extensions)
    {
        fprintf(stderr, "usage: opus_enc INPUT.wav OUTPUT.opus SERIAL application bitrate frame_ms fec bandwidth mode [ambisonics|dtx|qext|dred|alternate:LOW:HIGH:SECONDS]\n");
        return 2;
    }
    FILE *in = fopen(argv[1], "rb");
    FILE *out = fopen(argv[2], "wb");
    if (!in || !out) return 2;
    unsigned char wav[44];
    if (fread(wav, 1, 44, in) != 44) return 2;
    int channels = wav[22] | (wav[23] << 8);
    int rate = wav[24] | (wav[25] << 8) | (wav[26] << 16) | ((int)wav[27] << 24);
    int application = !strcmp(argv[4], "voip") ? OPUS_APPLICATION_VOIP : !strcmp(argv[4], "lowdelay") ? OPUS_APPLICATION_RESTRICTED_LOWDELAY : OPUS_APPLICATION_AUDIO;
    int bitrate = atoi(argv[5]);
    int frame_ms10 = (int)(atof(argv[6]) * 10 + 0.5);
    int frame = rate / 1000 * frame_ms10 / 10;
    int bandwidth = !strcmp(argv[8], "nb") ? OPUS_BANDWIDTH_NARROWBAND : !strcmp(argv[8], "mb") ? OPUS_BANDWIDTH_MEDIUMBAND : !strcmp(argv[8], "wb") ? OPUS_BANDWIDTH_WIDEBAND
        : !strcmp(argv[8], "swb") ? OPUS_BANDWIDTH_SUPERWIDEBAND : OPUS_BANDWIDTH_FULLBAND;
    int error = 0;
    int streams = 1, coupled = 0;
    OpusProjectionEncoder *projection = NULL;
    OpusEncoder *encoder = NULL;
    if (ambisonics)
    {
        projection = opus_projection_ambisonics_encoder_create(rate, channels, 3, &streams, &coupled, application, &error);
        if (!projection) return 2;
    }
    else
    {
        encoder = opus_encoder_create(rate, channels, application, &error);
        if (!encoder) return 2;
    }
#define CTL(...) (ambisonics ? opus_projection_encoder_ctl(projection, __VA_ARGS__) : opus_encoder_ctl(encoder, __VA_ARGS__))
    CTL(OPUS_SET_BITRATE(bitrate));
    CTL(OPUS_SET_INBAND_FEC(atoi(argv[7])));
    CTL(OPUS_SET_PACKET_LOSS_PERC(atoi(argv[7]) ? 20 : 0));
    if (strcmp(argv[8], "auto"))
    {
        CTL(OPUS_SET_MAX_BANDWIDTH(bandwidth));
        CTL(OPUS_SET_BANDWIDTH(bandwidth));
    }
    if (alternate)
    {
        CTL(OPUS_SET_VBR(0));
        CTL(OPUS_SET_COMPLEXITY(10));
    }
    if (!strcmp(argv[9], "silk")) CTL(OPUS_SET_FORCE_MODE_REQUEST, (opus_int32)1000);
    else if (!strcmp(argv[9], "hybrid")) CTL(OPUS_SET_FORCE_MODE_REQUEST, (opus_int32)1001);
    else if (!strcmp(argv[9], "celt")) CTL(OPUS_SET_FORCE_MODE_REQUEST, (opus_int32)1002);
    if (dtx) CTL(OPUS_SET_DTX(1));
#if defined(OPUS_SET_QEXT) && defined(OPUS_SET_DRED_DURATION)
    /* The extensions libopus 1.6.1 writes into the packet padding (opus_tool.build_enc_extensions): Opus HD, and DRED of up to 1 s of earlier audio. */
    if (argc == 11 && !strcmp(argv[10], "qext")) CTL(OPUS_SET_QEXT(1));
    if (argc == 11 && !strcmp(argv[10], "dred"))
    {
        CTL(OPUS_SET_PACKET_LOSS_PERC(20));
        CTL(OPUS_SET_DRED_DURATION(100));
    }
#endif
    opus_int32 lookahead = 0;
    CTL(OPUS_GET_LOOKAHEAD(&lookahead));
    int preskip = (int)((long)lookahead * 48000 / rate);
    long samples = 0, capacity = 1 << 20;
    int16_t *pcm = malloc(capacity * sizeof(int16_t) * channels);
    int16_t chunk[4096];
    size_t got;
    while ((got = fread(chunk, sizeof(int16_t), 4096, in)) > 0)
    {
        if ((samples + 4096) * channels > capacity * channels) { capacity *= 2; pcm = realloc(pcm, capacity * sizeof(int16_t) * channels); }
        memcpy(pcm + samples * channels, chunk, got * sizeof(int16_t));
        samples += got / channels;
    }
    long padded = ((samples + lookahead + frame - 1) / frame) * frame;
    pcm = realloc(pcm, (padded + frame) * sizeof(int16_t) * channels);
    memset(pcm + samples * channels, 0, (padded - samples) * sizeof(int16_t) * channels);

    ogg_stream_state os;
    ogg_stream_init(&os, atoi(argv[3]));
    unsigned char head[19 + 2 + 65004] = "OpusHead";
    long head_bytes = 19;
    head[8] = 1; head[9] = channels; head[10] = preskip & 0xFF; head[11] = preskip >> 8;
    put32(head + 12, rate); head[16] = head[17] = 0; head[18] = 0;
    if (ambisonics)
    {
        opus_int32 matrix_bytes = 0, gain = 0;
        opus_projection_encoder_ctl(projection, OPUS_PROJECTION_GET_DEMIXING_MATRIX_SIZE(&matrix_bytes));
        opus_projection_encoder_ctl(projection, OPUS_PROJECTION_GET_DEMIXING_MATRIX_GAIN(&gain));
        head[16] = gain & 0xFF; head[17] = (gain >> 8) & 0xFF; head[18] = 3; head[19] = streams; head[20] = coupled;
        opus_projection_encoder_ctl(projection, OPUS_PROJECTION_GET_DEMIXING_MATRIX(head + 21, matrix_bytes));
        head_bytes = 21 + matrix_bytes;
    }
    write_packet(&os, out, head, head_bytes, 0, 0, 0, 1);
    const char *vendor = opus_get_version_string();
    unsigned char tags[256];
    memcpy(tags, "OpusTags", 8);
    put32(tags + 8, (uint32_t)strlen(vendor));
    memcpy(tags + 12, vendor, strlen(vendor));
    put32(tags + 12 + strlen(vendor), 0);
    write_packet(&os, out, tags, 16 + (long)strlen(vendor), 0, 1, 0, 1);
    unsigned char packet[4000 * 8];
    long number = 2;
    for (long at = 0; at < padded; at += frame)
    {
        if (alternate) CTL(OPUS_SET_BITRATE((long)((double)at / rate / every) % 2 ? high : low));
        int bytes = ambisonics ? opus_projection_encode(projection, pcm + at * channels, frame, packet, sizeof packet) : opus_encode(encoder, pcm + at * channels, frame, packet, sizeof packet);
        if (bytes < 0) return 1;
        int last = at + frame >= padded;
        ogg_int64_t granule = (ogg_int64_t)(at + frame) * 48000 / rate;
        if (last) granule = (ogg_int64_t)samples * 48000 / rate + preskip;
        write_packet(&os, out, packet, bytes, granule, number++, last, last);
    }
    fclose(out);
    return 0;
}
