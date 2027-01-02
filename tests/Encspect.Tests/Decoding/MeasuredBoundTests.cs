using System.Buffers.Binary;
using System.Globalization;
using Encspect.Host;
using Xunit.Abstractions;

namespace Encspect.Tests.Decoding;

// One unit lost, or failing its checksum, at places spread over the fixtures of every lossy decoder and of the lossless ones: what is measured after it is within 4 LSB of 16 bits of the undamaged decode
// (docs/design/measured-bound.md). The committed run tries a few places of a few files; MEASURED_BOUND_PLACES tries that many places of each kind in every file the case names, MEASURED_BOUND_REPORT
// writes a line per damage to a file, and MEASURED_BOUND_CASE keeps one case. MeasuredBoundTests.Random.cs draws places at random instead.
public partial class MeasuredBoundTests(ITestOutputHelper output)
{
    private const int CommittedPlaces = 12;

    // The measured samples of a damaged decode that have no place in the undamaged one to compare with, per damage.
    internal const long MaximumUncompared = 0;

    // Files is a list of names, with a * for any text, in the fixtures; the committed run takes the first name's files.
    // Known is the largest difference of the committed run where the rule does not hold (docs/design/measured-bound.md), 0 where it does. A figure above full scale (32,768)
    // bounds nothing: that case is open.
    private sealed record Case(string Name, string Codec, DamageKind[] Kinds, string[] Files, double Known = 0)
    {
        public override string ToString() => Name;
    }

    private static readonly DamageKind[] Packets = [DamageKind.LostPacket, DamageKind.FailedPacket];
    private static readonly DamageKind[] Units = [DamageKind.LostUnit, DamageKind.FailedPacket];
    private static readonly DamageKind[] OwnChecks = [DamageKind.LostUnit, DamageKind.ZeroedUnit, DamageKind.FlippedUnit];

    // Damage that leaves a unit's start as it was, for the lossless decoders, which may write a part of a unit.
    private static readonly DamageKind[] Partway = [DamageKind.CutEnd, DamageKind.ZeroedTail];
    private static readonly DamageKind[] LosslessUnits = [.. OwnChecks, .. Partway];
    // Zeros at the end of a unit of a format without a check give samples nothing shows to be wrong: only a file that ends inside a unit is tried there.
    private static readonly DamageKind[] LosslessPackets = [.. Packets, DamageKind.CutEnd];

    private static readonly Case[] Cases =
    [
        new("Speex", "speex", Units, ["ogg/external-speexenc-wb-vbr.spx", "ogg/*.spx", "ogg/sample-kit/*.spx", "matroska/*.mka", "mp4/*.m4a"]),
        new("Opus", "opus", Units, ["ogg/external-opusenc-speech.opus", "ogg/*.opus", "ogg/sample-kit/*.opus", "matroska/*.mka", "matroska/*.webm", "mp4/*.m4a", "mp4/*.mp4"]),
        new("Vorbis", "vorbis", Units, ["ogg/external-oggenc-q5.ogg", "ogg/external-*.ogg", "ogg/sample-kit/*.ogg"]),
        new("AC-3", "ac-3", OwnChecks, ["ac3/external-aften-stereo-192k-blocksw.ac3", "ac3/external-*.ac3"]),
        new("E-AC-3", "e-ac-3", OwnChecks, ["ac3/external-ffmpeg-eac3-stereo-96k.eac3", "ac3/external-*.eac3", "ac3/eac3-*.eac3"]),
        new("E-AC-3 transients", "e-ac-3", OwnChecks, ["ac3/eac3-signal-transient.eac3"]),
        new("E-AC-3 enhanced coupling", "e-ac-3", OwnChecks, ["ac3/eac3-signal-ecpl.eac3"]),
        new("DTS", "dts", [DamageKind.LostUnit, DamageKind.ZeroedUnit], ["dts/external-ffmpeg-stereo-44k-256k.dts", "dts/external-*.dts", "dts/subframes-*.dts", "dts/core-*.dts", "dts/amode-*.dts", "dts/xch-coded.dts", "dts/xch-tones.dts", "dts/x96-coded.dts", "dts/x96-tones.dts", "dts/xbr-coded.dts", "dts/xbr-tones.dts"]),
        new("DTS in Matroska", "dts", [DamageKind.LostPacket, DamageKind.FailedPacket], ["matroska/external-mkvmerge-dts.mka", "matroska/external-ffmpeg-dts-51.mka", "matroska/dts-frames.mka"]),
        // The lossless extension's streams with band data CRC-16 words, which show a damaged frame.
        new("DTS-HD Master Audio lossless", "dts-xll", OwnChecks, ["dts/xll-coded/long-band-crc.dts"]),
        new("Musepack", "musepack", [DamageKind.LostUnit], ["musepack/external-mpcenc-standard.mpc", "musepack/external-*.mpc", "musepack/derived-*.mpc"]),
        new("Layer I", "mpeg-audio", OwnChecks, ["mpeg-audio/layer1/external-cro2-stereo.mp1", "mpeg-audio/layer1/external-*.mp1", "dcc-studio/*.mpp"]),
        new("Layer II", "mpeg-audio", OwnChecks, ["mpeg-audio/layer2/external-ffmpeg-mp2.mp2", "mpeg-audio/layer2/external-*.mp2", "mpeg-audio/layer2/external-philips-*.mp2", "mpeg-audio/layer2/external-mctoolame-*.mp2"]),
        new("Layer III", "mpeg-audio", OwnChecks, ["mpeg-audio/layer3/external-lame-crc.mp3", "mpeg-audio/layer3/external-*.mp3"]),
        new("Layer III in free format", "mpeg-audio", OwnChecks, ["mpeg-audio/layer3/external-lame-free-format.mp3"]),
        new("AAC", "aac", Packets, ["aac/ffmpeg-lc.m4a", "aac/apple-lc-*.m4a", "aac/faac-3.0*.m4a", "aac/fdkaac-lc*.m4a", "aac/ffmpeg-*.m4a", "aac/windows-lc-*.m4a"]),
        new("AAC in ADTS", "aac", OwnChecks, ["aac/adts/crc-blocks.aac", "aac/adts/ltp*.aac", "aac/adts/main-prediction*.aac", "aac/adts/crc-*.aac", "aac/adts/coupling*.aac", "aac/adts/intensity-noise.aac"]),
        new("HE-AAC", "aac", Packets, ["aac/windows-he-m4a-cbr-st44.m4a", "aac/apple-he*.m4a", "aac/fdkaac-he*.m4a", "aac/windows-he*.m4a", "aac/faac-*-he*.m4a"]),
        new("AAC-ELD", "aac", Packets, ["aac/xaac-eld-v2-44-512.m4a", "aac/xaac-eld-*.m4a", "aac/eld-*.m4a", "mp4/*eld*.m4a", "mp4/*-ld-*.m4a"]),
        new("Extended HE-AAC", "usac", Packets, ["aac/exhale-sbr.m4a", "aac/exhale*.m4a", "aac/xaac-*.m4a", "aac/xhe-*.m4a"]),
        new("WMA Standard", "wma", Packets, ["asf/external-windows-wma92-cbr-stereo-44k-128.wma", "asf/external-windows-wma92-*.wma", "asf/external-msaudio-*.wma", "asf/external-ffmpeg-wma*.wma"]),
        new("WMA Professional", "wma-pro", Packets, ["asf/external-windows-wma10pro-cbr-stereo-44k-128.wma", "asf/external-windows-wma10pro-*.wma"]),
        new("WMA Lossless", "wma-lossless", LosslessPackets, ["asf/external-windows-wma92lossless-stereo-44k-16.wma", "asf/external-windows-wma92lossless-*.wma", "matroska/external-ffmpeg-acm-wma-lossless.mka"]),
        new("WMA Voice", "wma-voice", Packets, ["asf/external-windows-wmavoice-cbr-mono-8k-8-speech.wma", "asf/external-windows-wmavoice-*.wma"]),
        new("GSM 6.10", "gsm610", [DamageKind.ZeroedGsmBlock], ["aiff/built-aifc-gsm-random-mono.aifc"]),
        new("WMA Voice of a steady tone", "wma-voice", Packets, ["asf/external-windows-wmavoice-cbr-mono-16k-16.wma"]),
        new("TrueHD", "truehd", LosslessUnits, ["truehd/external-truehd-stereo-48k-24.thd", "truehd/external-*.thd"]),
        new("MLP", "mlp", LosslessUnits, ["truehd/external-mlp-51-48k-24.mlp", "truehd/external-*.mlp"]),
        new("FLAC", "flac", LosslessUnits, ["flac/external-ffmpeg-16-in-24-mid-side-b512.flac", "flac/*.flac"]),
        new("ALAC", "alac", LosslessPackets, ["alac/external-alacconvert-16-stereo.m4a", "alac/*.m4a", "alac/*.mka"]),
        new("WavPack", "wavpack", LosslessUnits, ["wavpack/external-lossless-16-stereo-small-blocks.wv", "wavpack/*.wv"]),
        new("TTA", "tta", LosslessUnits, ["tta/external-many-frames-*.tta", "tta/*.tta"]),
        new("Monkey's Audio", "monkeys-audio", LosslessUnits, ["monkeys-audio/external-many-frames-*.ape", "monkeys-audio/*.ape"]),
        new("TAK", "tak", LosslessUnits, ["tak/external-pair-noisy-p4m.tak", "tak/*.tak"]),
        new("mp3PRO", "mp3pro", OwnChecks, ["mpeg-audio/mp3pro/external-lamex-mp3pro-vbr-v2-stereo.mp3", "mpeg-audio/mp3pro/external-*.mp3"]),
        new("MP3+V", "mp3v", OwnChecks, ["mpeg-audio/mp3v/external-plusv-44k-stereo-cbr64.mp3", "mpeg-audio/mp3v/*.mp3"]),
        new("mp3HD", "mp3hd", LosslessUnits, ["mpeg-audio/mp3hd/external-mp3hd-clicks-st44-cbr128.mp3", "mpeg-audio/mp3hd/*.mp3"]),
        new("MP3 Surround", "mp3surround", OwnChecks, ["mpeg-audio/mp3-surround/external-fhg-channels-in-turn.mp3", "mpeg-audio/mp3-surround/*.mp3"]),
    ];

    public static TheoryData<string> Names => [.. Cases.Select(c => c.Name)];

    // Files whose damage the harness cannot judge.
    private static readonly string[] Unjudged =
    [
        // States four channels and holds six: with two mono blocks lost the wrong statement fits what is left, and the channels are others than the undamaged decode's.
        "wavpack/built-channel-info-four.wv",
        // Its blocks lie past 2^31, further out than the harness holds, without any damage.
        "flac/built-old-variable-past-2-31.flac",
        // Its frames overlap in the undamaged decode (their numbers count half of their samples), so that what another frame wrote over is compared.
        "flac/built-block-size-out-of-range.flac",
        "flac/built-streaminfo-invalid.flac",
    ];

    // A file that an open case names is left to that case.
    private static string[] FilesOf(Case one, bool isSweep) =>
        [.. (isSweep ? one.Files : one.Files.Take(1)).SelectMany(name => Directory.GetFiles(Path.Combine(Fixtures.FixtureDirectory, Path.GetDirectoryName(name)!), Path.GetFileName(name)).Order(StringComparer.Ordinal)).Distinct()
            .Except(Cases.Where(c => c.Known > 0 && c != one).SelectMany(c => c.Files).Concat(Unjudged).Select(name => Path.Combine(Fixtures.FixtureDirectory, Path.GetDirectoryName(name)!, Path.GetFileName(name))))];

    // The AIFF-C file's frames of GSM 6.10, 30 times over: every one is a valid frame wherever it stands.
    private static byte[] Longer(byte[] file)
    {
        const int Times = 30;
        int common = file.AsSpan().IndexOf("COMM"u8) + 8;
        int sound = file.AsSpan().IndexOf("SSND"u8) + 8;
        byte[] frames = file[(sound + 8)..(sound + BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(sound - 4)))];
        byte[] data = [.. Enumerable.Repeat(frames, Times).SelectMany(f => f)];
        byte[] longer = [.. file[..(sound + 8)], .. data];
        BinaryPrimitives.WriteInt32BigEndian(longer.AsSpan(4), longer.Length - 8);
        BinaryPrimitives.WriteInt32BigEndian(longer.AsSpan(common + 2), Times * BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(common + 2)));
        BinaryPrimitives.WriteInt32BigEndian(longer.AsSpan(sound - 4), data.Length + 8);
        return longer;
    }

    private static DamageBench Bench(string path, string codec) =>
        new(Path.GetFileName(path), codec == "gsm610" ? Longer(File.ReadAllBytes(path)) : File.ReadAllBytes(path), codec);

    // Too few units to spread places over.
    private static bool IsTooShort(DamageBench bench) => Math.Max(bench.Units, bench.GsmBlocks) < 8 || bench.SampleRate <= 0;

    // The first unit that is damaged and the number of units, by the codec and the kind of damage.
    private static (int From, int Units) Places(DamageBench bench, string codec, DamageKind kind)
    {
        // The first packets of an Ogg stream are its headers; a unit lost before the format is recognized makes a stream that starts later.
        bool isPacket = kind is DamageKind.LostPacket or DamageKind.FailedPacket;
        // MPEG audio is swept from its first unit on: a stream's start there follows from its own frames alone.
        int from = codec is "mpeg-audio" or "mp3pro" or "mp3v" or "mp3surround" or "mp3hd" ? 0 : isPacket ? 3 : kind == DamageKind.LostUnit ? 1 : 4;
        return (from, isPacket ? bench.Packets : kind == DamageKind.ZeroedGsmBlock ? bench.GsmBlocks : bench.Units);
    }

    // Damage that the places of the cases do not hit: bits of a header that make another stream or configuration of the unit, or a frame that holds the next one, a first unit that is
    // no audio any more, a last unit that is lost, a transient stated further ahead than any before it, and the DTS subband prediction's long run.
    [Theory]
    [InlineData("matroska/external-mkvmerge-eac3.mka", "e-ac-3", DamageKind.FailedPacket, 13, 17)]
    [InlineData("matroska/external-mkvmerge-eac3.mka", "e-ac-3", DamageKind.FailedPacket, 13, 32)]
    [InlineData("matroska/external-mkvmerge-eac3.mka", "e-ac-3", DamageKind.FailedPacket, 13, 36)]
    [InlineData("ac3/external-ffmpeg-eac3-stereo-96k.eac3", "e-ac-3", DamageKind.FlippedUnit, 4, 18)]
    [InlineData("ac3/external-ffmpeg-eac3-stereo-96k.eac3", "e-ac-3", DamageKind.FlippedUnit, 4, 36)]
    [InlineData("matroska/external-mkvmerge-ac3.mka", "ac-3", DamageKind.FailedPacket, 13, 48)]
    [InlineData("matroska/external-mkvmerge-dts.mka", "dts", DamageKind.FailedPacket, 20, 60)]
    [InlineData("ac3/eac3-signal-transient.eac3", "e-ac-3", DamageKind.ZeroedUnit, 0, -1)]
    [InlineData("ac3/external-aften-stereo-192k-blocksw.ac3", "ac-3", DamageKind.ZeroedUnit, 0, -1)]
    [InlineData("dts/external-ffmpeg-stereo-44k-256k.dts", "dts", DamageKind.ZeroedUnit, 0, -1)]
    [InlineData("ac3/eac3-signal-transient-far.eac3", "e-ac-3", DamageKind.ZeroedUnit, 11, -1)]
    [InlineData("ac3/eac3-signal-transient-far.eac3", "e-ac-3", DamageKind.LostUnit, 6, -1)]
    [InlineData("dts/subframes-huffman.dts", "dts", DamageKind.LostUnit, 1, -1)]
    [InlineData("ac3/external-ffmpeg-eac3-stereo-96k.eac3", "e-ac-3", DamageKind.FlippedUnit, 0, 18)]
    [InlineData("matroska/external-mkvmerge-eac3.mka", "e-ac-3", DamageKind.FailedPacket, 0, 17)]
    [InlineData("matroska/external-mkvmerge-ac3.mka", "ac-3", DamageKind.FailedPacket, 0, 42)]
    [InlineData("dts/external-ffmpeg-5.1-48k-768k.dts", "dts", DamageKind.FlippedUnit, 20, 49)]
    // Speex's trial decodes agree and part again: with one further disturbance in place of two, 44 LSB off.
    [InlineData("ogg/external-speexenc-nb-decaying-notes.spx", "speex", DamageKind.LostUnit, 121, -1)]
    // The same for SILK: noise with level steps under a switched voice, 50 LSB off with one.
    [InlineData("ogg/external-libopus-mono-silk-wb-level-steps.opus", "opus", DamageKind.LostUnit, 238, -1)]
    // The padding bit: the frame is one byte short, and the frames after it reach back over the byte that is left over.
    [InlineData("mpeg-audio/layer3/external-lame-nogap-second.mp3", "mpeg-audio", DamageKind.FlippedUnit, 16, 22)]
    // A lost frame makes its predecessor look twice as long.
    [InlineData("mpeg-audio/layer3/external-lame-free-format.mp3", "mpeg-audio", DamageKind.ZeroedUnit, 18, -1)]
    // Extended HE-AAC without SBR, the unit before one with an audio pre-roll lost: the linear prediction core's filter and memory (unit 13) and the ACELP gain threshold (unit 41) stay unknown behind it.
    [InlineData("aac/xaac-switched-random-access-no-sbr.m4a", "usac", DamageKind.LostPacket, 13, -1)]
    [InlineData("aac/xaac-switched-random-access-no-sbr.m4a", "usac", DamageKind.LostPacket, 41, -1)]
    // A bit of a pre-roll's UsacConfig: no other configuration is taken from a unit that fails its checksum, and after a lost unit the change back counts as a gap.
    [InlineData("aac/xaac-switched-random-access-no-sbr.m4a", "usac", DamageKind.FailedPacket, 14, 50)]
    [InlineData("aac/xaac-switched-random-access-no-sbr.m4a", "usac", DamageKind.FlippedUnit, 28, 79)]
    // The configuration really changes at a unit that fails its checksum: it is not known until the next pre-roll states it.
    [InlineData("aac/xaac-fd-config-change.m4a", "usac", DamageKind.FailedPacket, 14, -1)]
    [InlineData("aac/xaac-fd-config-change.m4a", "usac", DamageKind.LostPacket, 14, -1)]
    // The unit after the lost one draws its pre-roll's noise first, which an undamaged decode does not: the two are compared with noise filling's signs taken out.
    [InlineData("aac/exhale-silent-lead.m4a", "usac", DamageKind.LostPacket, 83, -1)]
    [InlineData("aac/exhale-silent-lead.m4a", "usac", DamageKind.FailedPacket, 83, -1)]
    internal void WhatIsMeasuredAfterThisDamageIsTheUndamagedDecode(string file, string codec, DamageKind kind, int unit, int bit)
    {
        var bench = new DamageBench(Path.GetFileName(file), File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, file)), codec) { Bits = bit < 0 ? null : [bit] };

        DamageOutcome outcome = bench.Apply(new Damage(kind, unit, 0));

        Assert.True(outcome.LargestInStep <= DamageRule.MaximumFor(codec), string.Create(CultureInfo.InvariantCulture, $"{outcome.LargestInStep:F1} LSB off"));
        Assert.InRange(outcome.Uncompared, 0, MaximumUncompared);
        Assert.Equal(0, outcome.Unchecked);
    }

    // Damages by their seed, which picks the bits flipped, and the second unit where two are damaged: the lines the random run prints.
    // Layer III frames after a damaged one that read main data out of its bytes: one that fails its CRC-16 and one that cannot be read. The seeds are flips of several bits.
    [Theory]
    [InlineData("mpeg-audio/layer3/external-lame-crc-tag.mp3", "mpeg-audio", DamageKind.FlippedUnit, 12, 378)]
    [InlineData("mpeg-audio/layer3/external-lame380w-cbr.mp3", "mpeg-audio", DamageKind.FlippedUnit, 50, 1557)]
    // Layer I: a damaged header splits the stream, which starts again after frames that fail their CRC-16.
    [InlineData("mpeg-audio/layer1/external-xing-layer1.mp1", "mpeg-audio", DamageKind.FlippedUnit, 166, 7878)]
    [InlineData("mpeg-audio/layer1/external-xing-layer1.mp1", "mpeg-audio", DamageKind.FlippedUnit, 168, 81052)]
    // mp3HD: lines that damage changed can pass their check, where another check fails over bytes of the same or a neighboring frame.
    [InlineData("mpeg-audio/mp3hd/external-mp3hd-opposite-st44.mp3", "mp3hd", DamageKind.FlippedUnit, 6, 49257)]
    [InlineData("mpeg-audio/mp3hd/external-mp3hd-mo48-cbr64.mp3", "mp3hd", DamageKind.FlippedUnit, 5, 32045)]
    [InlineData("mpeg-audio/mp3hd/external-mp3hd-high-st32-cbr80.mp3", "mp3hd", DamageKind.FlippedUnit, 4, 81750)]
    [InlineData("mpeg-audio/mp3hd/external-mp3hd-mo48-cbr64.mp3", "mp3hd", DamageKind.FlippedUnit, 18, 73713)]
    [InlineData("mpeg-audio/mp3hd/external-mp3hd-high-st32-cbr80.mp3", "mp3hd", DamageKind.FlippedUnit, 1, 55784)]
    [InlineData("mpeg-audio/mp3hd/external-mp3hd-opposite-st44.mp3", "mp3hd", DamageKind.FlippedUnit, 3, 43273)]
    [InlineData("mpeg-audio/mp3hd/external-mp3hd-opposite-st44.mp3", "mp3hd", DamageKind.FlippedUnit, 5, 65588)]
    [InlineData("mpeg-audio/mp3hd/external-mp3hd-st44-title.mp3", "mp3hd", DamageKind.FlippedUnit, 9, 94687)]
    // A flipped bsid makes the frame one of another program: the AC-3 stream it is missing from follows a gap.
    [InlineData("ac3/external-aften-stereo-192k-blocksw.ac3", "ac-3", DamageKind.FlippedUnit, 5, 816)]
    // A failed packet that reads as no audio is skipped, and what follows it follows a gap.
    [InlineData("ogg/external-oggenc-managed.ogg", "vorbis", DamageKind.FailedPacket, 9, 65704)]
    // A failed packet of WMA Professional loses its frames, and what follows them follows a gap.
    [InlineData("asf/external-windows-wma10pro-cbr-5.1-48k-384.wma", "wma-pro", DamageKind.FailedPacket, 5, 44243)]
    // Two packets lost: what the decoder writes right after the second gap is compared where the first one has moved it.
    [InlineData("asf/external-windows-wma92-cbr-stereo-44k-192.wma", "wma", DamageKind.LostPacket, 4, 97705, 6)]
    // WMA Lossless: the run of the last packet, held after a frame failed in it, was read again at the end of the stream.
    [InlineData("asf/external-windows-wma92lossless-stereo-44k-16.wma", "wma-lossless", DamageKind.FailedPacket, 14, 48387)]
    // WMA Lossless: after a lost frame a frame of raw samples read from bits that are no frame start was written, the decoder not yet waiting for a seekable packet.
    [InlineData("asf/external-windows-wma92lossless-stereo-44k-16-latency-enc100.wma", "wma-lossless", DamageKind.FailedPacket, 17, 4955)]
    // Intensity stereo positions from before two lost frames, in a granule whose channels differ in block type: no check can show it.
    [InlineData("mpeg-audio/mp3hd/built-mp3hd-block-types-st48.mp3", "mp3hd", DamageKind.ZeroedUnit, 2, 0, 5)]
    [InlineData("mpeg-audio/mp3hd/built-mp3hd-block-types-st48.mp3", "mp3hd", DamageKind.ZeroedUnit, 4, 0, 5)]
    // Free format: a zeroed frame before the last one, which the frame before it took in, is no change of the frame length.
    [InlineData("mpeg-audio/layer3/external-lame-free-format.mp3", "mpeg-audio", DamageKind.ZeroedUnit, 18, 0, 20)]
    // The same a frame earlier: three headers are left at the new spacing, and the frame of the last is cut at the end.
    [InlineData("mpeg-audio/layer3/external-lame-free-format-640.mp3", "mpeg-audio", DamageKind.ZeroedUnit, 17, 0, 19)]
    // Positions a damaged frame wrote, read by a later granule.
    [InlineData("mpeg-audio/mp3hd/built-mp3hd-block-types-st48.mp3", "mp3hd", DamageKind.FlippedUnit, 6, 1062)]
    [InlineData("mpeg-audio/mp3hd/built-mp3hd-block-types-st48.mp3", "mp3hd", DamageKind.FlippedUnit, 6, 249)]
    [InlineData("mpeg-audio/mp3hd/built-mp3hd-block-types-st48.mp3", "mp3hd", DamageKind.FlippedUnit, 6, 271)]
    [InlineData("mpeg-audio/mp3hd/built-mp3hd-block-types-st48.mp3", "mp3hd", DamageKind.FlippedUnit, 6, 464)]
    [InlineData("mpeg-audio/mp3hd/built-mp3hd-block-types-st48.mp3", "mp3hd", DamageKind.FlippedUnit, 6, 2935)]
    [InlineData("mpeg-audio/mp3hd/built-mp3hd-block-types-st48.mp3", "mp3hd", DamageKind.FlippedUnit, 9, 2176)]
    [InlineData("mpeg-audio/mp3hd/built-mp3hd-block-types-st48.mp3", "mp3hd", DamageKind.FlippedUnit, 9, 1243)]
    [InlineData("mpeg-audio/mp3hd/built-mp3hd-block-types-st48.mp3", "mp3hd", DamageKind.FlippedUnit, 9, 217)]
    [InlineData("mpeg-audio/mp3hd/built-mp3hd-block-types-st48.mp3", "mp3hd", DamageKind.FlippedUnit, 9, 1620)]
    // mp3HD: two of the four flipped bits cancel in a granule check's sum, so that what they give is damage nothing shows.
    [InlineData("mpeg-audio/mp3hd/external-mp3hd-comment-mo44-cbr64.mp3", "mp3hd", DamageKind.FlippedUnit, 3, 68806)]
    // WavPack: a flipped block index, which no CRC covers, places the block before what is written, where the measurements stop.
    [InlineData("wavpack/external-ffmpeg-silence-16-in-24.wv", "wavpack", DamageKind.FlippedUnit, 55, 60802)]
    [InlineData("wavpack/external-ffmpeg-silence-16-in-24.wv", "wavpack", DamageKind.FlippedUnit, 24, 79118)]
    // WavPack: or far past it, where the block, whose audio its CRC vouches for, is measured and compared with what it holds undamaged.
    [InlineData("wavpack/external-ffmpeg-silence-16-in-24.wv", "wavpack", DamageKind.FlippedUnit, 30, 77141)]
    [InlineData("wavpack/external-ffmpeg-silence-16-in-24.wv", "wavpack", DamageKind.FlippedUnit, 81, 32515)]
    // WMA Voice's superframes between two damaged packets: the bench knows each by the packet it was read in.
    [InlineData("asf/external-windows-wmavoice-cbr-mono-8k-4-speech.wma", "wma-voice", DamageKind.LostPacket, 5, 0, 10)]
    [InlineData("asf/external-windows-wmavoice-cbr-mono-8k-5.wma", "wma-voice", DamageKind.FailedPacket, 6, 38868, 11)]
    // The last packet lost after another: the superframe the parser holds to the end is not the packet before's. And a first packet lost, on speech, noise and a tone.
    [InlineData("asf/external-windows-wmavoice-cbr-mono-11k-10-noise.wma", "wma-voice", DamageKind.LostPacket, 1, 0, 6)]
    [InlineData("asf/external-windows-wmavoice-cbr-mono-8k-8-speech.wma", "wma-voice", DamageKind.LostPacket, 0, 0)]
    [InlineData("asf/external-windows-wmavoice-cbr-mono-8k-8-noise.wma", "wma-voice", DamageKind.LostPacket, 0, 0)]
    [InlineData("asf/external-windows-wmavoice-cbr-mono-16k-16.wma", "wma-voice", DamageKind.LostPacket, 0, 0)]
    // DTS-HD Master Audio over a core with subband prediction: a lost core frame leaves the core's histories in doubt, at 48 kHz and (twice the samples to settle) at 96 kHz,
    // one frame without predictor history and a joint subband among them; and a packet that fails its container's check.
    [InlineData("dts/xll-coded/core-residual-long.dts", "dts-xll", DamageKind.LostUnit, 1, 0)]
    [InlineData("dts/xll-coded/core-residual-long.dts", "dts-xll", DamageKind.LostUnit, 5, 0)]
    [InlineData("dts/xll-coded/core-residual-long.dts", "dts-xll", DamageKind.LostUnit, 11, 0)]
    [InlineData("dts/xll-coded/core-residual-long-96k.dts", "dts-xll", DamageKind.LostUnit, 5, 0)]
    [InlineData("dts/xll-coded/core-residual-long-96k.dts", "dts-xll", DamageKind.LostUnit, 13, 0)]
    [InlineData("dts/xll-coded/core-residual-long-in-mp4.mp4", "dts-xll", DamageKind.FailedPacket, 5, 1)]
    [InlineData("dts/xll-coded/core-residual-long-in-mp4.mp4", "dts-xll", DamageKind.FailedPacket, 13, 2)]
    internal void WhatIsMeasuredAfterThisSeededDamageIsTheUndamagedDecode(string file, string codec, DamageKind kind, int unit, int seed, int second = 0)
    {
        DamageBench bench = Bench(Path.Combine(Fixtures.FixtureDirectory, file), codec);

        DamageOutcome outcome = bench.Apply(new Damage(kind, unit, seed, second));

        Assert.True(outcome.LargestInStep <= DamageRule.MaximumFor(codec), string.Create(CultureInfo.InvariantCulture, $"{outcome.LargestInStep:F1} LSB off"));
        Assert.InRange(outcome.Uncompared, 0, MaximumUncompared);
        Assert.Equal(0, outcome.Unchecked);
    }

    // Damage in the middle of a DTS-HD Master Audio file over a core that starts a new stream, whose session follows a loss: a core header field (bit 50 is in FSIZE, 40
    // in NBLKS), and 2,048 bytes of noise.
    [Theory]
    [InlineData(5, 50)]
    [InlineData(13, 40)]
    [InlineData(9, -2048)]
    public void WhatIsMeasuredAfterADamagedCoreHeaderOfALosslessStreamIsTheUndamagedDecode(int unit, int bit)
    {
        string path = Path.Combine(Fixtures.FixtureDirectory, "dts/xll-coded/core-residual-long.dts");
        long[] bits = bit > 0 ? [bit] : [.. Enumerable.Range(0, -bit).Select(i => (i * 8L) + (i % 7))];
        var bench = new DamageBench(path, File.ReadAllBytes(path), "dts-xll") { Bits = bits };

        DamageOutcome outcome = bench.Apply(new Damage(DamageKind.FlippedUnit, unit, 0));

        Assert.Equal((0.0, 0L, 0L), (outcome.LargestInStep, outcome.Uncompared, outcome.Unchecked));
    }

    // How many samples a lost core frame of a DTS-HD Master Audio stream leaves out of the measurements, beside its own: as many as the core's rules need, and no more
    // (docs/design/dts-xll-core.md). The frames after the lost one decide: predicted from their history, without prediction, with a joint subband, without predictor history.
    [Theory]
    [InlineData("dts/xll-coded/core-residual-long.dts", 1, 3552)]
    [InlineData("dts/xll-coded/core-residual-long.dts", 5, 1504)]
    [InlineData("dts/xll-coded/core-residual-long.dts", 11, 480)]
    [InlineData("dts/xll-coded/core-residual-long.dts", 15, 480)]
    [InlineData("dts/xll-coded/core-residual-long-96k.dts", 11, 960)]
    public void ALostCoreFrameLeavesOutWhatItMustAndNoMore(string file, int unit, long leftOut)
    {
        DamageBench bench = Bench(Path.Combine(Fixtures.FixtureDirectory, file), "dts-xll");

        DamageOutcome outcome = bench.Apply(new Damage(DamageKind.LostUnit, unit, 0));

        Assert.Equal((0.0, leftOut), (outcome.LargestInStep, outcome.LeftOut));
    }

    // A bit of a core frame's audio data flips and the packet fails the container's check: the core state it leaves is in doubt, so what it reaches into is left out.
    [Theory]
    [InlineData(5, 820)]
    [InlineData(2, 700)]
    public void WhatIsMeasuredAfterAPacketThatFailsItsCheckWithADamagedCoreIsTheUndamagedDecode(int unit, int bit)
    {
        string path = Path.Combine(Fixtures.FixtureDirectory, "dts/xll-coded/core-residual-long-in-mp4.mp4");
        var bench = new DamageBench(path, File.ReadAllBytes(path), "dts-xll") { Bits = [bit] };

        DamageOutcome outcome = bench.Apply(new Damage(DamageKind.FailedPacket, unit, 0));

        Assert.Equal((0.0, 0L), (outcome.LargestInStep, outcome.Uncompared));
    }

    // Flipped bits in a core frame's data that still parse and give samples outside the storage width: the frame is left out, and what its core's state reaches into too.
    [Theory]
    [InlineData(2, "1020,1021,1022,1023,1024,1027,1031,1033,1034,1035,1037,1038")]
    [InlineData(9, "1007,1008,1009,1010,1011,1013,1015")]
    [InlineData(17, "1043,1044,1048,1049,1054,1058,1059,1063")]
    public void WhatIsMeasuredAfterSamplesOutsideTheWidthFromADamagedCoreIsTheUndamagedDecode(int unit, string bits)
    {
        string path = Path.Combine(Fixtures.FixtureDirectory, "dts/xll-coded/core-residual-long.dts");
        var bench = new DamageBench(path, File.ReadAllBytes(path), "dts-xll") { Bits = [.. bits.Split(',').Select(b => long.Parse(b, CultureInfo.InvariantCulture))] };

        DamageOutcome outcome = bench.Apply(new Damage(DamageKind.FlippedUnit, unit, 0));

        Assert.Equal((0.0, 0L), (outcome.LargestInStep, outcome.Uncompared));
        Assert.True(outcome.LeftOut > 0, "no sample was left out");
    }

    // A lost core frame followed by units whose lossless headers cannot be read: those give the core's state only, and what the loss leaves in doubt is still left out
    // behind them.
    [Theory]
    [InlineData("dts/xll-coded/core-residual-long-96k.dts", 5, 2)]
    [InlineData("dts/xll-coded/core-residual-long-96k.dts", 6, 1)]
    [InlineData("dts/xll-coded/core-residual-long.dts", 6, 1)]
    [InlineData("dts/xll-coded/core-residual-long.dts", 10, 1)]
    public void WhatIsMeasuredAfterALostCoreFrameAndUnreadLosslessHeadersIsTheUndamagedDecode(string file, int unit, int unread)
    {
        string path = Path.Combine(Fixtures.FixtureDirectory, file);
        var bench = new DamageBench(path, File.ReadAllBytes(path), "dts-xll") { Spoiled = [.. Enumerable.Range(unit + 1, unread)], SpoiledAt = [0x41, 0xA2, 0x95, 0x47] };

        DamageOutcome outcome = bench.Apply(new Damage(DamageKind.LostUnit, unit, 0));

        Assert.Equal((0.0, 0L), (outcome.LargestInStep, outcome.Uncompared));
    }

    // A unit lost, or one whose XCh extension cannot be read, in a lossless stream over a 6.1 core: the center surround's state is lost with the rest, and what is
    // measured afterwards is the undamaged decode.
    [Theory]
    [InlineData(1, false)]
    [InlineData(6, false)]
    [InlineData(15, false)]
    [InlineData(1, true)]
    [InlineData(6, true)]
    [InlineData(15, true)]
    public void WhatIsMeasuredAfterADamagedUnitOverAnXchCoreIsTheUndamagedDecode(int unit, bool spoilsXch)
    {
        const string name = "dts/xll-coded/core-residual-6-1-long.dts";
        string path = Path.Combine(Fixtures.FixtureDirectory, name);
        byte[] data = File.ReadAllBytes(path);
        long bit = XchSyncBit(data, unit);
        var bench = new DamageBench(path, data, "dts-xll") { Bits = [bit] };

        DamageOutcome outcome = bench.Apply(new Damage(spoilsXch ? DamageKind.FlippedUnit : DamageKind.LostUnit, unit, 0));

        Assert.Equal((0.0, 0L), (outcome.LargestInStep, outcome.Uncompared));
    }

    // A unit that needs no core, its XCh without the synchronization word or with a channel count that cannot be read, in a session over an XCh core: the center surround's state is lost
    // there, and nothing measured after it is wrong.
    [Theory]
    [InlineData(6, false)]
    [InlineData(6, true)]
    [InlineData(12, false)]
    [InlineData(12, true)]
    public void WhatIsMeasuredAfterACorelessUnitWithALostXchIsTheUndamagedDecode(int unit, bool spoilsHeader)
    {
        string path = Path.Combine(Fixtures.FixtureDirectory, "dts/xll-coded/core-residual-6-1-mixed.dts");
        byte[] data = File.ReadAllBytes(path);
        // The count of XCh's channels (6.4.3) follows its synchronization word, XChFSIZE and AMODE.
        var bench = new DamageBench(path, data, "dts-xll") { Bits = [XchSyncBit(data, unit) + (spoilsHeader ? 46 : 0)] };

        DamageOutcome outcome = bench.Apply(new Damage(DamageKind.FlippedUnit, unit, 0));

        Assert.Equal((0.0, 0L), (outcome.LargestInStep, outcome.Uncompared));
    }

    // The center surround's history is still unknown in units that do not take it, and the unit that takes it next does not predict it: its filter's history is wrong all
    // the same, and nothing of it is measured.
    [Fact]
    public void WhatIsMeasuredWhereTheCenterSurroundIsTakenUpAgainIsTheUndamagedDecode()
    {
        string path = Path.Combine(Fixtures.FixtureDirectory, "dts/xll-coded/core-residual-6-1-center-turns.dts");
        byte[] data = File.ReadAllBytes(path);
        var bench = new DamageBench(path, data, "dts-xll") { Bits = [XchSyncBit(data, 6)] };

        DamageOutcome outcome = bench.Apply(new Damage(DamageKind.FlippedUnit, 6, 0));

        Assert.Equal((0.0, 0L), (outcome.LargestInStep, outcome.Uncompared));
    }

    // The first bit of the unit's XCh synchronization word, counted from its core synchronization word.
    private static long XchSyncBit(byte[] data, int unit) => 8L * data.AsSpan(CoreStart(data, unit)).IndexOf(new byte[] { 0x5A, 0x5A, 0x5A, 0x5A });

    private static int CoreStart(byte[] data, int unit) =>
        Enumerable.Range(0, data.Length - 3).Where(i => data.AsSpan(i, 4).SequenceEqual(new byte[] { 0x7F, 0xFE, 0x80, 0x01 })).ElementAt(unit);

    // A file whose start is cut off, inside a frame or at its end, with bytes that are no audio before the rest: the stream starts late, and what is measured is still the undamaged decode's.
    // Formats whose decoding starts from a header at the file's start (Musepack, TTA, ADIF and the like) cannot start late.
    [Theory]
    [InlineData("mpeg-audio/layer3/external-lame-crc.mp3", "mpeg-audio")]
    [InlineData("mpeg-audio/layer2/external-ffmpeg-mp2.mp2", "mpeg-audio")]
    [InlineData("mpeg-audio/layer1/external-cro2-stereo.mp1", "mpeg-audio")]
    [InlineData("mpeg-audio/layer3/external-lame-free-format.mp3", "mpeg-audio")]
    [InlineData("mpeg-audio/mp3pro/external-lamex-mp3pro-vbr-v2-stereo.mp3", "mp3pro")]
    [InlineData("mpeg-audio/mp3v/external-plusv-44k-stereo-cbr64.mp3", "mp3v")]
    [InlineData("mpeg-audio/mp3-surround/external-fhg-channels-in-turn.mp3", "mp3surround")]
    [InlineData("ac3/external-aften-stereo-192k-blocksw.ac3", "ac-3")]
    [InlineData("ac3/external-ffmpeg-eac3-stereo-96k.eac3", "e-ac-3")]
    [InlineData("ac3/eac3-signal-ecpl.eac3", "e-ac-3")]
    [InlineData("dts/external-ffmpeg-stereo-44k-256k.dts", "dts")]
    [InlineData("truehd/external-truehd-stereo-48k-24.thd", "truehd")]
    [InlineData("truehd/external-mlp-51-48k-24.mlp", "mlp")]
    [InlineData("wavpack/external-lossless-16-stereo-small-blocks.wv", "wavpack")]
    [InlineData("aac/apple-lc-adts-cbr-st44.aac", "aac")]
    [InlineData("aac/faac-3.0-mix-intensity-adts.aac", "aac")]
    [InlineData("aac/ffmpeg-ltp.aac", "aac")]
    [InlineData("aac/ffmpeg-main.aac", "aac")]
    [InlineData("aac/adts/coupling-independent-pce.aac", "aac")]
    [InlineData("aac/fdkaac-he-adts.aac", "aac")]
    [InlineData("aac/fdkaac-he-v2-adts.aac", "aac")]
    [InlineData("aac/faac-3.0-he-adts.aac", "aac")]
    [InlineData("aac/faac-3.0-he-v2-adts.aac", "aac")]
    [InlineData("aac/faac-2.2-he-mono-adts.aac", "aac")]
    [InlineData("aac/apple-hev2-adts-cbr-st44.aac", "aac")]
    [InlineData("aac/windows-he-adts-sinkwriter-st44.aac", "aac")]
    [InlineData("dts/xll-coded/core-residual-long.dts", "dts-xll")]
    [InlineData("dts/xll-coded/core-residual-long-96k.dts", "dts-xll")]
    internal void WhatIsMeasuredAfterACutStartIsTheUndamagedDecode(string file, string codec)
    {
        AssertCutStarts(Bench(Path.Combine(Fixtures.FixtureDirectory, file), codec), codec);
    }

    // HE-AAC whose SBR header comes only every so many frames, so that a late start runs some without one: a Windows file's access units in ADTS frames.
    [Fact]
    public void WhatIsMeasuredAfterACutStartWithALateSbrHeaderIsTheUndamagedDecode()
    {
        string path = Path.Combine(Fixtures.FixtureDirectory, "aac/windows-he-m4a-cbr-st44.m4a");
        // AAC LC, 22,050 Hz (index 7), two channels, no CRC.
        byte[] adts = [.. Bench(path, "aac").UnitBytes().SelectMany(u => (byte[])[0xFF, 0xF1, 0x5C, (byte)(0x80 | ((u.Length + 7) >> 11)), (byte)((u.Length + 7) >> 3), (byte)((((u.Length + 7) & 7) << 5) | 0x1F), 0xFC, .. u])];

        AssertCutStarts(new DamageBench("windows-he.aac", adts, "aac"), "aac");
    }

    // A cut at a frame's start and one inside it, at several places of the stream.
    private static void AssertCutStarts(DamageBench bench, string codec)
    {
        var worst = new List<string>();
        foreach (int unit in new[] { 1, 2, 5, 9, bench.Units / 3, bench.Units / 2 }.Where(u => u < bench.Units - 4).Distinct())
        {
            foreach (int into in new[] { 0, 7 })
            {
                DamageOutcome outcome = bench.Apply(new Damage(DamageKind.CutStart, unit, into));
                if (outcome.LargestInStep > DamageRule.MaximumFor(codec) || outcome.Uncompared > MaximumUncompared || outcome.Unchecked > 0)
                {
                    worst.Add(string.Create(CultureInfo.InvariantCulture, $"unit {unit}+{into}: {outcome.LargestInStep:F1} LSB off, {outcome.Uncompared} uncompared, {outcome.Unchecked} unchecked"));
                }
            }
        }

        Assert.True(worst.Count == 0, string.Join("\n", worst));
    }

    // A flipped bit of the bitrate field makes the stream's first frame hold the next one exactly: cut there, as later frames are, by the spacing of the frame after.
    [Theory]
    [InlineData("external-lame-no-reservoir.mp3")]
    [InlineData("external-twolame-mpeg2-mono.mp2")]
    [InlineData("external-twolame-crc-stereo.mp2")]
    [InlineData("external-xing-layer1.mp1")]
    public void WhatIsMeasuredAfterAFirstFrameThatHoldsTheNextIsTheUndamagedDecode(string file)
    {
        string path = Fixtures.Mpeg(file);
        var bench = new DamageBench(path, File.ReadAllBytes(path), "mpeg-audio") { Bits = [17] };

        DamageOutcome outcome = bench.Apply(new Damage(DamageKind.FlippedUnit, 0, 0));

        Assert.True(outcome.LargestInStep <= DamageRule.MaximumLsb, string.Create(CultureInfo.InvariantCulture, $"{outcome.LargestInStep:F1} LSB off"));
    }

    // As above, with the false headers in the audio data saying that they carry no CRC-16, so that none fails: the stream is still the one of two starts back.
    [Fact]
    public void WhatIsMeasuredAfterASplitThatNoCheckShowsIsTheUndamagedDecode()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio/layer1/external-xing-layer1.mp1"));
        for (int i = 0; i + 1 < file.Length; i++)
        {
            if (file[i] == 0xFF && file[i + 1] == 0xFE)
            {
                file[i + 1] = 0xFF;
            }
        }

        var bench = new DamageBench("external-xing-layer1.mp1", file, "mpeg-audio") { Bits = [14, 19] };

        DamageOutcome outcome = bench.Apply(new Damage(DamageKind.FlippedUnit, 168, 0));

        Assert.True(outcome.LargestInStep <= DamageRule.MaximumLsb, string.Create(CultureInfo.InvariantCulture, $"{outcome.LargestInStep:F1} LSB off"));
    }

    // The MP3 frames of the built mp3HD file without its tag: granules whose channels differ in block type read intensity stereo positions the right channel's
    // scalefactors do not give, which earlier granules, lost ones among them, must not fill.
    [Theory]
    [InlineData(DamageKind.ZeroedUnit, 5, 6)]
    [InlineData(DamageKind.ZeroedUnit, 6, 7)]
    [InlineData(DamageKind.ZeroedUnit, 11, 0)]
    internal void WhatIsMeasuredAfterLostFramesBesideAChangeOfBlockTypeIsTheUndamagedDecode(DamageKind kind, int unit, int second)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "mpeg-audio/mp3hd/built-mp3hd-block-types-st48.mp3"));
        int tag = 10 + ((file[6] << 21) | (file[7] << 14) | (file[8] << 7) | file[9]);
        var bench = new DamageBench("built-mp3hd-block-types-st48-core.mp3", file[tag..], "mpeg-audio");

        DamageOutcome outcome = bench.Apply(new Damage(kind, unit, 0, second));

        Assert.True(outcome.LargestInStep <= DamageRule.MaximumLsb, string.Create(CultureInfo.InvariantCulture, $"{outcome.LargestInStep:F1} LSB off"));
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void WhatIsMeasuredAfterADamagedUnitIsTheUndamagedDecode(string name)
    {
        bool isSweep = int.TryParse(Environment.GetEnvironmentVariable("MEASURED_BOUND_PLACES"), out int places);
        if (isSweep && Environment.GetEnvironmentVariable("MEASURED_BOUND_CASE") is { } only && only != name)
        {
            return;
        }

        Case one = Cases.Single(c => c.Name == name);
        var lines = new List<string>();
        double worst = 0;
        long uncompared = 0;
        long unverified = 0;
        int tried = 0;
        var skipped = new List<string>();
        foreach (string path in FilesOf(one, isSweep))
        {
            string file = Path.GetRelativePath(Fixtures.FixtureDirectory, path);
            DamageBench bench = Bench(path, one.Codec);
            if (IsTooShort(bench))
            {
                skipped.Add(file);
                continue;
            }

            foreach (DamageKind kind in one.Kinds)
            {
                (int from, int units) = Places(bench, one.Codec, kind);
                int count = Math.Min(isSweep ? places : CommittedPlaces, units - from);
                for (int i = 0; i < count; i++)
                {
                    // Spread over the stream, the first and the last units included.
                    int unit = from + (int)((long)i * (units - from - 1) / Math.Max(1, count - 1));
                    DamageOutcome o = bench.Apply(new Damage(kind, unit, (unit * 31) + i));
                    tried++;
                    worst = o.IsRevealed ? Math.Max(worst, o.LargestInStep) : worst;
                    uncompared = o.IsRevealed ? Math.Max(uncompared, o.Uncompared) : uncompared;
                    unverified = Math.Max(unverified, o.Unchecked);
                    lines.Add(string.Create(CultureInfo.InvariantCulture,
                        $"{name}\t{file}\t{kind}\t{unit}\t{(o.IsRevealed ? 1 : 0)}\t{o.Largest:F2}\t{o.LargestInStep:F2}\t{o.LastPast}\t{o.Need}\t{o.LeftOut}\t{bench.SampleRate}\t{bench.Samples}\t{o.Uncompared}\t{o.Unchecked}"));
                }
            }
        }

        string summary = string.Create(CultureInfo.InvariantCulture, $"{name}: {tried} damages, at most {worst:F1} LSB off, at most {uncompared} measured samples uncompared, {unverified} unchecked");
        output.WriteLine(summary);
        foreach (string file in skipped)
        {
            output.WriteLine($"{name}: skipped {file}, fewer than 8 units");
            lines.Add($"{name}\t{file}\tskipped, fewer than 8 units");
        }

        if (Environment.GetEnvironmentVariable("MEASURED_BOUND_REPORT") is { } report)
        {
            File.AppendAllLines(report, lines);
            return;
        }

        Assert.True(tried > 0, $"{name}: no file");
        Assert.True(uncompared <= MaximumUncompared && unverified == 0, summary + "\n" + string.Join("\n", lines));
        Assert.True(worst <= Math.Max(DamageRule.MaximumFor(one.Codec), one.Known), summary + "\n" + string.Join("\n", lines));
        Assert.True(one.Known == 0 || worst > DamageRule.MaximumFor(one.Codec), $"{name} keeps the rule now: its Known goes");
    }
}
