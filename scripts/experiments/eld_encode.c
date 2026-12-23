/* Experiment (branch ci/exp-eld-opus): encodes a 16-bit PCM WAV with Apple's AudioConverter (public API only) to AAC-ELD formats, writes M4A, raw units and the
 * magic cookie, and decodes the units back with AudioConverter to float WAV. Prints one JSON object per attempt on stdout.
 *
 *   eld_encode info                                  the encoder's formats, rates, channels and bitrates
 *   eld_encode encode IN.wav FORMAT RATE CHANNELS BITRATE MODE OUTPREFIX    MODE: default|cbr|abr|cvbr|vbr
 *
 *   clang -O1 -o eld_encode eld_encode.c -framework AudioToolbox -framework CoreAudio -framework CoreFoundation
 */
#include <AudioToolbox/AudioToolbox.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

static UInt32 code(const char *s) { return ((UInt32)s[0] << 24) | ((UInt32)s[1] << 16) | ((UInt32)s[2] << 8) | (UInt32)s[3]; }

static void ranges(const char *name, UInt32 property, UInt32 specifierSize, const void *specifier)
{
    UInt32 size = 0;
    OSStatus status = AudioFormatGetPropertyInfo(property, specifierSize, specifier, &size);
    printf("\"%s\":{\"status\":%d,\"values\":[", name, (int)status);
    if (!status && size)
    {
        AudioValueRange *r = malloc(size);
        status = AudioFormatGetProperty(property, specifierSize, specifier, &size, r);
        for (UInt32 i = 0; !status && i < size / sizeof *r; i++) printf("%s[%.0f,%.0f]", i ? "," : "", r[i].mMinimum, r[i].mMaximum);
        free(r);
    }
    printf("]}");
}

static void info(void)
{
    const char *formats[] = {"aacl", "aace", "aacf", "aacg"};
    for (int i = 0; i < 4; i++)
    {
        UInt32 id = code(formats[i]);
        printf("{\"format\":\"%s\",", formats[i]);
        ranges("bitrates", kAudioFormatProperty_AvailableEncodeBitRates, sizeof id, &id);
        printf(",");
        ranges("sampleRates", kAudioFormatProperty_AvailableEncodeSampleRates, sizeof id, &id);
        UInt32 size = 0;
        OSStatus status = AudioFormatGetPropertyInfo(kAudioFormatProperty_AvailableEncodeChannelLayoutTags, 0, NULL, &size);
        AudioStreamBasicDescription d = {0};
        d.mFormatID = id;
        UInt32 channels[32];
        size = sizeof channels;
        status = AudioFormatGetProperty(kAudioFormatProperty_AvailableEncodeNumberChannels, sizeof d, &d, &size, channels);
        printf(",\"channels\":{\"status\":%d,\"values\":[", (int)status);
        for (UInt32 c = 0; !status && c < size / 4; c++) printf("%s%d", c ? "," : "", (int)channels[c]);
        printf("]}");
        size = 0;
        status = AudioFormatGetPropertyInfo(kAudioFormatProperty_Encoders, sizeof id, &id, &size);
        printf(",\"encoders\":{\"status\":%d,\"count\":%d}}\n", (int)status, (int)(size / sizeof(AudioClassDescription)));
    }
}

typedef struct { const char *data; UInt32 frames, position, bytesPerFrame, channels; } PcmSource;

static OSStatus pcmInput(AudioConverterRef c, UInt32 *packets, AudioBufferList *list, AudioStreamPacketDescription **d, void *user)
{
    PcmSource *s = user;
    UInt32 left = s->frames - s->position;
    if (*packets > left) *packets = left;
    list->mBuffers[0].mNumberChannels = s->channels;
    list->mBuffers[0].mData = (void *)(s->data + (size_t)s->position * s->bytesPerFrame);
    list->mBuffers[0].mDataByteSize = *packets * s->bytesPerFrame;
    s->position += *packets;
    return 0;
}

typedef struct { unsigned char *data; AudioStreamPacketDescription *d; UInt32 count, next, channels; AudioStreamPacketDescription one; } Units;

static OSStatus unitInput(AudioConverterRef c, UInt32 *packets, AudioBufferList *list, AudioStreamPacketDescription **d, void *user)
{
    Units *u = user;
    if (u->next >= u->count) { *packets = 0; list->mBuffers[0].mDataByteSize = 0; return 0; }
    *packets = 1;
    u->one = u->d[u->next];
    list->mBuffers[0].mNumberChannels = u->channels;
    list->mBuffers[0].mData = u->data + u->one.mStartOffset;
    list->mBuffers[0].mDataByteSize = u->one.mDataByteSize;
    u->one.mStartOffset = 0;
    if (d) *d = &u->one;
    u->next++;
    return 0;
}

static unsigned char *readWav(const char *path, UInt32 *rate, UInt32 *channels, UInt32 *bytes)
{
    FILE *f = fopen(path, "rb");
    if (!f) exit(2);
    fseek(f, 0, SEEK_END);
    long n = ftell(f);
    fseek(f, 0, SEEK_SET);
    unsigned char *all = malloc(n);
    if (fread(all, 1, n, f) != (size_t)n) exit(2);
    fclose(f);
    for (long at = 12; at + 8 <= n;)
    {
        UInt32 size;
        memcpy(&size, all + at + 4, 4);
        if (!memcmp(all + at, "fmt ", 4)) { *channels = all[at + 10]; memcpy(rate, all + at + 12, 4); }
        if (!memcmp(all + at, "data", 4)) { *bytes = size; return all + at + 8; }
        at += 8 + size + (size & 1);
    }
    exit(2);
}

static void floatWav(const char *path, const float *samples, UInt32 frames, UInt32 channels, UInt32 rate)
{
    FILE *f = fopen(path, "wb");
    UInt32 bytes = frames * channels * 4, riff = 36 + bytes, sixteen = 16, avg = rate * channels * 4;
    UInt16 tag = 3, ch = channels, block = channels * 4, bits = 32;
    fwrite("RIFF", 1, 4, f); fwrite(&riff, 4, 1, f); fwrite("WAVEfmt ", 1, 8, f); fwrite(&sixteen, 4, 1, f);
    fwrite(&tag, 2, 1, f); fwrite(&ch, 2, 1, f); fwrite(&rate, 4, 1, f); fwrite(&avg, 4, 1, f); fwrite(&block, 2, 1, f); fwrite(&bits, 2, 1, f);
    fwrite("data", 1, 4, f); fwrite(&bytes, 4, 1, f); fwrite(samples, 4, (size_t)frames * channels, f);
    fclose(f);
}

static void asbd(const char *name, const AudioStreamBasicDescription *d)
{
    printf(",\"%s\":{\"rate\":%.0f,\"flags\":%u,\"framesPerPacket\":%u,\"channels\":%u}", name, d->mSampleRate, (unsigned)d->mFormatFlags, (unsigned)d->mFramesPerPacket, (unsigned)d->mChannelsPerFrame);
}

#define STEP(name, call) do { status = (call); printf(",\"%s\":%d", name, (int)status); } while (0)

int main(int argc, char **argv)
{
    if (argc == 2) { info(); return 0; }
    if (argc != 9) return 2;
    const char *format = argv[3], *mode = argv[7], *prefix = argv[8];
    UInt32 inRate = 0, inChannels = 0, pcmBytes = 0;
    unsigned char *pcm = readWav(argv[2], &inRate, &inChannels, &pcmBytes);
    AudioStreamBasicDescription in = {inRate, kAudioFormatLinearPCM, kAudioFormatFlagIsSignedInteger | kAudioFormatFlagIsPacked, 2 * inChannels, 1, 2 * inChannels, inChannels, 16, 0};
    AudioStreamBasicDescription out = {0};
    out.mFormatID = code(format);
    out.mSampleRate = atof(argv[4]);
    out.mChannelsPerFrame = atoi(argv[5]);
    UInt32 bitrate = atoi(argv[6]), size = sizeof out;
    OSStatus status;
    printf("{\"input\":\"%s\",\"format\":\"%s\",\"askedRate\":%s,\"askedChannels\":%s,\"askedBitrate\":%u,\"mode\":\"%s\",\"output\":\"%s\"", argv[2], format, argv[4], argv[5], (unsigned)bitrate, mode, prefix);
    STEP("formatInfo", AudioFormatGetProperty(kAudioFormatProperty_FormatInfo, 0, NULL, &size, &out));
    asbd("asbd", &out);
    AudioConverterRef encoder = NULL;
    STEP("new", AudioConverterNew(&in, &out, &encoder));
    if (status) { printf("}\n"); return 1; }
    if (strcmp(mode, "default"))
    {
        UInt32 m = !strcmp(mode, "cbr") ? kAudioCodecBitRateControlMode_Constant : !strcmp(mode, "abr") ? kAudioCodecBitRateControlMode_LongTermAverage
            : !strcmp(mode, "cvbr") ? kAudioCodecBitRateControlMode_VariableConstrained : kAudioCodecBitRateControlMode_Variable;
        STEP("setMode", AudioConverterSetProperty(encoder, kAudioCodecPropertyBitRateControlMode, sizeof m, &m));
    }
    if (bitrate) STEP("setBitrate", AudioConverterSetProperty(encoder, kAudioConverterEncodeBitRate, sizeof bitrate, &bitrate));
    UInt32 value = 0;
    size = sizeof value;
    if (!AudioConverterGetProperty(encoder, kAudioConverterEncodeBitRate, &size, &value)) printf(",\"bitrate\":%u", (unsigned)value);
    const UInt32 lists[] = {kAudioConverterApplicableEncodeBitRates, kAudioConverterApplicableEncodeSampleRates};
    const char *listNames[] = {"applicableBitrates", "applicableSampleRates"};
    for (int i = 0; i < 2; i++)
    {
        AudioValueRange r[128];
        size = sizeof r;
        if (AudioConverterGetProperty(encoder, lists[i], &size, r)) continue;
        printf(",\"%s\":[", listNames[i]);
        for (UInt32 k = 0; k < size / sizeof *r; k++) printf("%s[%.0f,%.0f]", k ? "," : "", r[k].mMinimum, r[k].mMaximum);
        printf("]");
    }
    size = sizeof out;
    if (!AudioConverterGetProperty(encoder, kAudioConverterCurrentOutputStreamDescription, &size, &out)) asbd("current", &out);
    UInt32 maxPacket = 0;
    size = sizeof maxPacket;
    STEP("maxPacket", AudioConverterGetProperty(encoder, kAudioConverterPropertyMaximumOutputPacketSize, &size, &maxPacket));
    if (status || !maxPacket) { printf("}\n"); return 1; }

    PcmSource source = {(const char *)pcm, pcmBytes / (2 * inChannels), 0, 2 * inChannels, inChannels};
    UInt32 capacity = 4096, count = 0;
    unsigned char *data = malloc((size_t)capacity * maxPacket), *one = malloc(maxPacket);
    AudioStreamPacketDescription *descriptions = malloc(capacity * sizeof *descriptions);
    SInt64 used = 0;
    while (count < capacity)
    {
        UInt32 packets = 1;
        AudioStreamPacketDescription d = {0};
        AudioBufferList list = {1, {{out.mChannelsPerFrame, maxPacket, one}}};
        status = AudioConverterFillComplexBuffer(encoder, pcmInput, &source, &packets, &list, &d);
        if (status || !packets) break;
        memcpy(data + used, one + d.mStartOffset, d.mDataByteSize);
        descriptions[count] = d;
        descriptions[count].mStartOffset = used;
        used += d.mDataByteSize;
        count++;
    }
    printf(",\"fill\":%d,\"packets\":%u,\"bytes\":%lld", (int)status, (unsigned)count, (long long)used);
    if (status || !count) { printf("}\n"); return 1; }
    AudioConverterPrimeInfo prime = {0, 0};
    size = sizeof prime;
    AudioConverterGetProperty(encoder, kAudioConverterPrimeInfo, &size, &prime);
    printf(",\"leading\":%u,\"trailing\":%u", (unsigned)prime.leadingFrames, (unsigned)prime.trailingFrames);
    UInt32 cookieSize = 0;
    unsigned char cookie[4096];
    STEP("cookieInfo", AudioConverterGetPropertyInfo(encoder, kAudioConverterCompressionMagicCookie, &cookieSize, NULL));
    if (cookieSize > sizeof cookie) cookieSize = 0;
    if (cookieSize) STEP("cookie", AudioConverterGetProperty(encoder, kAudioConverterCompressionMagicCookie, &cookieSize, cookie));
    printf(",\"cookieBytes\":%u", (unsigned)cookieSize);

    char path[1024];
    snprintf(path, sizeof path, "%s.cookie", prefix);
    FILE *f = fopen(path, "wb");
    fwrite(cookie, 1, cookieSize, f);
    fclose(f);
    snprintf(path, sizeof path, "%s.units", prefix);
    f = fopen(path, "wb");
    for (UInt32 i = 0; i < count; i++)
    {
        UInt32 n = descriptions[i].mDataByteSize;
        unsigned char length[4] = {n >> 24, n >> 16, n >> 8, n};
        fwrite(length, 1, 4, f);
        fwrite(data + descriptions[i].mStartOffset, 1, n, f);
    }
    fclose(f);

    snprintf(path, sizeof path, "%s.m4a", prefix);
    CFURLRef url = CFURLCreateFromFileSystemRepresentation(NULL, (const UInt8 *)path, strlen(path), false);
    AudioFileID file = NULL;
    STEP("m4aCreate", AudioFileCreateWithURL(url, kAudioFileM4AType, &out, kAudioFileFlags_EraseFile, &file));
    if (!status)
    {
        if (cookieSize) STEP("m4aCookie", AudioFileSetProperty(file, kAudioFilePropertyMagicCookieData, cookieSize, cookie));
        UInt32 packets = count;
        STEP("m4aWrite", AudioFileWritePackets(file, false, (UInt32)used, descriptions, 0, &packets, data));
        SInt64 total = (SInt64)count * out.mFramesPerPacket;
        AudioFilePacketTableInfo table = {total - prime.leadingFrames - prime.trailingFrames, (SInt32)prime.leadingFrames, (SInt32)prime.trailingFrames};
        STEP("m4aPacketTable", AudioFileSetProperty(file, kAudioFilePropertyPacketTableInfo, sizeof table, &table));
        STEP("m4aClose", AudioFileClose(file));
    }

    AudioStreamBasicDescription floats = {out.mSampleRate, kAudioFormatLinearPCM, kAudioFormatFlagIsFloat | kAudioFormatFlagIsPacked, 4 * out.mChannelsPerFrame, 1, 4 * out.mChannelsPerFrame, out.mChannelsPerFrame, 32, 0};
    AudioConverterRef decoder = NULL;
    STEP("decoderNew", AudioConverterNew(&out, &floats, &decoder));
    if (!status)
    {
        if (cookieSize) STEP("decoderCookie", AudioConverterSetProperty(decoder, kAudioConverterDecompressionMagicCookie, cookieSize, cookie));
        Units units = {data, descriptions, count, 0, out.mChannelsPerFrame, {0}};
        UInt32 room = (count + 4) * (out.mFramesPerPacket ? out.mFramesPerPacket : 2048), got = 0;
        float *samples = malloc((size_t)room * floats.mBytesPerFrame);
        while (got < room)
        {
            UInt32 frames = room - got > 1024 ? 1024 : room - got;
            AudioBufferList list = {1, {{floats.mChannelsPerFrame, frames * floats.mBytesPerFrame, samples + (size_t)got * floats.mChannelsPerFrame}}};
            status = AudioConverterFillComplexBuffer(decoder, unitInput, &units, &frames, &list, NULL);
            got += frames;
            if (status || !frames) break;
        }
        printf(",\"decode\":%d,\"decodedFrames\":%u", (int)status, (unsigned)got);
        snprintf(path, sizeof path, "%s.ref.wav", prefix);
        floatWav(path, samples, got, floats.mChannelsPerFrame, (UInt32)floats.mSampleRate);
    }
    printf("}\n");
    return 0;
}
