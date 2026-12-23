/* Experiment (branch ci/exp-eld-opus): encodes 48 kHz 16-bit raw PCM with libopus's public API and reports the modes the TOC bytes name.
 *
 *   opus_switch < jobs > results           one job per line: ID PCM CHANNELS APP RC BITRATE FRAME_MS COMPLEXITY SCHEDULE
 *   opus_switch write OUT.opus PACKETS < one job line       writes the first PACKETS packets as Ogg Opus
 *
 * APP: voip|audio|lowdelay; RC: vbr|cvbr|cbr; SCHEDULE: const | alt:LO:HI:SECONDS | step:LO:HI:SECONDS | sig:SECONDS (signal hint voice/music in turn) |
 * voice | music (fixed signal hint) | wb (maximum bandwidth wideband) */
#include <ogg/ogg.h>
#include <opus.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

static struct { char path[512]; int16_t *data; long samples; } cache[64];

static int16_t *load(const char *path, long *samples)
{
    int i;
    for (i = 0; cache[i].data; i++)
        if (!strcmp(cache[i].path, path)) { *samples = cache[i].samples; return cache[i].data; }
    FILE *f = fopen(path, "rb");
    if (!f) exit(2);
    fseek(f, 0, SEEK_END);
    long n = ftell(f);
    fseek(f, 0, SEEK_SET);
    cache[i].data = malloc(n);
    if (fread(cache[i].data, 1, n, f) != (size_t)n) exit(2);
    fclose(f);
    snprintf(cache[i].path, sizeof cache[i].path, "%s", path);
    *samples = cache[i].samples = n / 2;
    return cache[i].data;
}

static void page(ogg_stream_state *os, FILE *out, int flush)
{
    ogg_page og;
    while ((flush ? ogg_stream_flush(os, &og) : ogg_stream_pageout(os, &og)) > 0)
    {
        fwrite(og.header, 1, og.header_len, out);
        fwrite(og.body, 1, og.body_len, out);
    }
}

static void packet_in(ogg_stream_state *os, unsigned char *data, long bytes, ogg_int64_t granule, long number, int eos)
{
    ogg_packet op = {data, bytes, number == 0, eos, granule, number};
    ogg_stream_packetin(os, &op);
}

int main(int argc, char **argv)
{
    int writing = argc == 4 && !strcmp(argv[1], "write");
    long limit = writing ? atol(argv[3]) : 0;
    char line[1024];
    while (fgets(line, sizeof line, stdin))
    {
        char id[64], path[512], app[16], rc[8], schedule[64];
        int channels, bitrate, frame_ms, complexity, error = 0;
        if (sscanf(line, "%63s %511s %d %15s %7s %d %d %d %63s", id, path, &channels, app, rc, &bitrate, &frame_ms, &complexity, schedule) != 9) return 2;
        long samples, total;
        int16_t *pcm = load(path, &samples);
        total = samples / channels;
        int application = !strcmp(app, "voip") ? OPUS_APPLICATION_VOIP : !strcmp(app, "lowdelay") ? OPUS_APPLICATION_RESTRICTED_LOWDELAY : OPUS_APPLICATION_AUDIO;
        OpusEncoder *e = opus_encoder_create(48000, channels, application, &error);
        if (!e) return 2;
        opus_encoder_ctl(e, OPUS_SET_BITRATE(bitrate));
        opus_encoder_ctl(e, OPUS_SET_VBR(strcmp(rc, "cbr") != 0));
        opus_encoder_ctl(e, OPUS_SET_VBR_CONSTRAINT(!strcmp(rc, "cvbr")));
        opus_encoder_ctl(e, OPUS_SET_COMPLEXITY(complexity));
        opus_int32 lookahead = 0;
        opus_encoder_ctl(e, OPUS_GET_LOOKAHEAD(&lookahead));
        int lo = 0, hi = 0, kind = 0;
        double every = 0;
        if (sscanf(schedule, "alt:%d:%d:%lf", &lo, &hi, &every) == 3) kind = 1;
        else if (sscanf(schedule, "step:%d:%d:%lf", &lo, &hi, &every) == 3) kind = 2;
        else if (sscanf(schedule, "sig:%lf", &every) == 1) kind = 3;
        else if (!strcmp(schedule, "voice")) opus_encoder_ctl(e, OPUS_SET_SIGNAL(OPUS_SIGNAL_VOICE));
        else if (!strcmp(schedule, "music")) opus_encoder_ctl(e, OPUS_SET_SIGNAL(OPUS_SIGNAL_MUSIC));
        else if (!strcmp(schedule, "wb")) opus_encoder_ctl(e, OPUS_SET_MAX_BANDWIDTH(OPUS_BANDWIDTH_WIDEBAND));

        FILE *out = NULL;
        ogg_stream_state os;
        if (writing)
        {
            out = fopen(argv[2], "wb");
            ogg_stream_init(&os, 0x45584f50);
            unsigned char head[19] = "OpusHead";
            head[8] = 1; head[9] = channels; head[10] = lookahead & 255; head[11] = lookahead >> 8; head[12] = 0x80; head[13] = 0xbb;
            packet_in(&os, head, 19, 0, 0, 0);
            page(&os, out, 1);
            unsigned char tags[256] = "OpusTags";
            const char *vendor = opus_get_version_string();
            uint32_t n = strlen(vendor);
            memcpy(tags + 8, &n, 4);
            memcpy(tags + 12, vendor, n);
            memset(tags + 12 + n, 0, 4);
            packet_in(&os, tags, 16 + n, 0, 1, 0);
            page(&os, out, 1);
        }

        int frame = 48 * frame_ms;
        long frames = total / frame, k, bytes = 0, silk = 0, hybrid = 0, celt = 0, s2c = 0, c2s = 0, first_s2c = -1, first_c2s = -1, at_s2c = 0, at_c2s = 0, at_all = 0, first_all = -1;
        int previous = -1, seen = 0;
        unsigned char data[8000];
        char runs[400] = "";
        long run = 0;
        for (k = 0; k < frames && !(writing && k >= limit); k++)
        {
            double t = k * frame_ms / 1000.0;
            if (kind == 1) opus_encoder_ctl(e, OPUS_SET_BITRATE((long)(t / every) % 2 ? hi : lo));
            if (kind == 2) opus_encoder_ctl(e, OPUS_SET_BITRATE(t >= every ? hi : lo));
            if (kind == 3) opus_encoder_ctl(e, OPUS_SET_SIGNAL((long)(t / every) % 2 ? OPUS_SIGNAL_MUSIC : OPUS_SIGNAL_VOICE));
            int n = opus_encode(e, pcm + k * frame * channels, frame, data, sizeof data);
            if (n < 1) return 3;
            bytes += n;
            int config = data[0] >> 3, mode = config < 12 ? 0 : config < 16 ? 1 : 2;
            silk += mode == 0; hybrid += mode == 1; celt += mode == 2;
            seen |= 1 << mode;
            if (previous == 0 && mode == 2) { s2c++; if (first_s2c < 0) { first_s2c = k; at_s2c = bytes; } }
            if (previous == 2 && mode == 0) { c2s++; if (first_c2s < 0) { first_c2s = k; at_c2s = bytes; } }
            if (seen == 7 && first_all < 0) { first_all = k; at_all = bytes; }
            if (mode != previous && previous >= 0 && strlen(runs) < sizeof runs - 16) sprintf(runs + strlen(runs), "%c%ld,", "SHC"[previous], run);
            run = mode != previous ? 1 : run + 1;
            previous = mode;
            if (writing)
            {
                int last = k == frames - 1 || k == limit - 1;
                packet_in(&os, data, n, (ogg_int64_t)(k + 1) * frame, k + 2, last);
                page(&os, out, last);
            }
        }
        if (strlen(runs) < sizeof runs - 16 && previous >= 0) sprintf(runs + strlen(runs), "%c%ld", "SHC"[previous], run);
        opus_encoder_destroy(e);
        if (writing)
        {
            ogg_stream_clear(&os);
            fclose(out);
            continue;
        }
        printf("%s\t%ld\t%ld\t%ld\t%ld\t%ld\t%ld\t%ld\t%ld\t%ld\t%ld\t%ld\t%ld\t%ld\t%s\n",
               id, bytes, silk, hybrid, celt, s2c, c2s, first_s2c, at_s2c, first_c2s, at_c2s, first_all, at_all, frames, runs);
    }
    return 0;
}
