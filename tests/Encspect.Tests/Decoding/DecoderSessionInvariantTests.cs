using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Decoding;

// The invariant the GUI's captions rest on (docs/design/spectral-analysis.md, "GUI"): a stream a parser reports through a codec route
// (ParseStream, ParsePackets) or as its own format, with the codec of a registered decoder, starts a decoding session in every analysis,
// so its Verification says NotRequested and the front end can offer to decode it. A stream without a Verification is read as "not decoded
// here", which is only true where its container does not hand it to its codec's parser (`*.codec-not-analyzed`).
public class DecoderSessionInvariantTests
{
    // Every fixture folder is walked, with its topic folders, but these: regression inputs of the fuzzer that are built to break a parser.
    private static readonly string[] SkippedFolders = ["fuzz", "ogg/fuzz"];

    // The codec name each registered decoder's parser reports, by the decoder's ID.
    private static readonly Dictionary<string, string> DecoderOfCodec = new(StringComparer.Ordinal)
    {
        // The names a container or an extension gives where the parser reports a stream of its own: DTS-HD (its core starts the session), Speex without its mode, ASF's and
        // MP4's names of MPEG audio, WavPack in Matroska.
        ["DTS Express"] = "dts",
        ["WavPack correction data"] = "wavpack",
        ["DTS-HD Master Audio"] = "dts",
        ["DTS-HD High Resolution Audio"] = "dts",
        ["DTS-HD Master Audio + DTS:X"] = "dts",
        ["DTS-HD Master Audio + DTS:X IMAX"] = "dts",
        ["Speex"] = "speex",
        ["WavPack"] = "wavpack",
        [CodecNames.MpegAudioLayerIAndII] = "mpeg-audio",
        [CodecNames.MpegAudioLayerIII] = "mpeg-audio",
        ["MPEG-1 audio"] = "mpeg-audio",
        ["mp3HD"] = "mp3hd",
        ["FLAC"] = "flac",
        ["WavPack lossless"] = "wavpack",
        ["WavPack hybrid"] = "wavpack",
        ["WavPack lossy"] = "wavpack",
        ["Monkey's Audio"] = "monkeys-audio",
        ["TTA"] = "tta",
        ["TAK"] = "tak",
        ["Apple Lossless"] = "alac",
        ["Dolby TrueHD"] = "truehd",
        ["MLP"] = "mlp",
        ["Vorbis"] = "vorbis",
        ["Opus"] = "opus",
        ["Speex narrowband"] = "speex",
        ["Speex wideband"] = "speex",
        ["Speex ultra-wideband"] = "speex",
        ["AC-3"] = "ac-3",
        ["E-AC-3"] = "e-ac-3",
        ["AAC LC"] = "aac",
        ["AAC Main"] = "aac",
        ["AAC SSR"] = "aac",
        ["AAC LTP"] = "aac",
        ["ER AAC LC"] = "aac",
        ["ER AAC LTP"] = "aac",
        ["ER AAC LD"] = "aac",
        ["ER AAC ELD"] = "aac",
        ["ER AAC ELD with SBR"] = "aac",
        ["HE-AAC"] = "aac",
        ["HE-AAC v2"] = "aac",
        ["ER AAC LD"] = "aac",
        ["ER AAC ELD"] = "aac",
        ["ER AAC ELD with SBR"] = "aac",
        ["ER AAC ELD"] = "aac",
        ["ER AAC ELD with SBR"] = "aac",
        ["ER AAC ELD with MPEG Surround"] = "aac",
        ["ER AAC ELD with SBR and MPEG Surround"] = "aac",
        ["Extended HE-AAC (USAC)"] = "usac",
        ["Windows Media Audio 1"] = "wma",
        ["Windows Media Audio 2"] = "wma",
        ["Windows Media Audio Professional"] = "wma-pro",
        ["Windows Media Audio Lossless"] = "wma-lossless",
        ["Windows Media Audio Voice"] = "wma-voice",
        ["MPEG-1 Layer I"] = "mpeg-audio",
        ["MPEG-1 Layer II"] = "mpeg-audio",
        ["MPEG-1 Layer III"] = "mpeg-audio",
        ["MPEG-2 Layer I"] = "mpeg-audio",
        ["MPEG-2 Layer II"] = "mpeg-audio",
        ["MPEG-2 Layer III"] = "mpeg-audio",
        ["MPEG-2.5 Layer I"] = "mpeg-audio",
        ["MPEG-2.5 Layer II"] = "mpeg-audio",
        ["MPEG-2.5 Layer III"] = "mpeg-audio",
        ["MPEG-2 multilingual Layer II"] = "mpeg-multilingual",
        ["Musepack SV4"] = "musepack",
        ["Musepack SV5"] = "musepack",
        ["Musepack SV6"] = "musepack",
        ["Musepack SV7"] = "musepack",
        ["Musepack SV8"] = "musepack",
        ["DTS"] = "dts",
        ["DTS-ES"] = "dts",
        ["DTS 96/24"] = "dts",
        ["PCM"] = "pcm",
        ["PCM (floating-point)"] = "pcm",
        [CodecNames.ALaw] = "pcm",
        [CodecNames.MuLaw] = "pcm",
        ["Microsoft ADPCM"] = "adpcm",
        ["IMA ADPCM"] = "adpcm",
        ["GSM 6.10"] = "gsm610",
    };

    // Streams of these fixtures are reported as PCM and have no session, although no finding says a container did not hand them over: the
    // parser starts the `pcm` session only where `PcmCoding` can describe the stream (docs/design/spectral-analysis.md, "Data that is not PCM
    // stays out"), and these files declare a format or data it cannot: a float of 16 bits,
    // a 14-byte format chunk, a sample size of 0, a sample size that contradicts the type's width, a data chunk or sound chunk that is missing or has no frames, A-law with a sample size other than 8 bits or none.
    private const string NotDescribable = "PcmCoding cannot describe the stream";
    private const string CompandedWidth = "PcmCoding cannot describe the stream: A-law and mu-law have 8 bits, and the file states another width (wav.companded-bits) or none (a 14-byte format chunk)";

    // Excluded files with streams of both kinds: some have a session, the others have a header the decoder refuses.
    private static readonly HashSet<string> Mixed = new(StringComparer.Ordinal) { "ogg/opus-head-invalid.opus", "dts/zero-bytes-before-extension-substream.dts" };

    private const string LosslessWithoutCore = "a DTS-HD Master Audio stream of extension substreams only: no core frame, which the DTS session starts at, and the lossless extension is not decoded";

    private const string VoiceRefused = "a configuration the Voice description refuses (as FFmpeg does), so the stream is described by the container's figures and not decoded";

    private static readonly Dictionary<string, string> Excluded = new(StringComparer.Ordinal)
    {
        ["mp4/cenc-eac3.m4a"] = "the samples are encrypted, so the container hands over no E-AC-3 frame",
        ["mp4/ffmpeg-cenc-eac3.mp4"] = "the samples are encrypted, so the container hands over no E-AC-3 frame",
        ["ac3/reduced-rate.eac3"] = "E-AC-3 at a reduced sample rate (fscod2) has a bit allocation A/52 does not specify, so it is not decoded",
        ["asf/voice-config-align.asf"] = VoiceRefused,
        ["asf/voice-config-denoise.asf"] = VoiceRefused,
        ["asf/voice-config-extra.asf"] = VoiceRefused,
        ["asf/voice-config-rate-low.asf"] = VoiceRefused,
        ["asf/voice-config-rate.asf"] = VoiceRefused,
        ["asf/voice-config-size.asf"] = VoiceRefused,
        ["asf/voice-config-table.asf"] = VoiceRefused,
        ["wav/built-alaw-16-bits.wav"] = CompandedWidth,
        ["wav/built-format-14-bytes-alaw.wav"] = CompandedWidth,
        ["wav/built-float-16-bits.wav"] = NotDescribable,
        ["wav/built-format-14-bytes-pcm.wav"] = NotDescribable,
        ["aiff/built-sample-size-mismatch.aifc"] = "a float type with another sample size (aiff.sample-size-mismatch), so the bytes have no reading and no session starts",
        ["wav/built-pcm-24-bit-wide-slots.wav"] = "a block alignment that states a wider slot for each channel than the sample, where no specification read says where the sample sits (wav.block-align-mismatch), so no session starts",
        ["wav/built-wavl-list-odd-pieces.wav"] = "the pieces of a wavl list that are not whole sample frames (wav.partial-sample-frame), so the list is not decoded and no session starts",
        ["aiff/built-aifc-gsm.aifc"] = "GSM 6.10 of two channels, which the coding does not have (the decoder takes one), so no session starts",
        ["wav/built-zero-bits.wav"] = NotDescribable,
        ["matroska/acm-pcm-layout.mka"] = NotDescribable,
        ["matroska/encrypted-vorbis.mka"] = "the container hands over the headers and no audio packet (its samples are encrypted), and the Vorbis session starts at the first audio packet",
        ["matroska/vorbis-private-zlib-framing.mka"] = "a header libvorbis refuses (the framing bit of a header in the CodecPrivate), so the stream is parsed and not decoded",
        ["matroska/compression-bzlib.mka"] = "the container hands over no audio packet the Opus session can read (its frames are encrypted or compressed in a way the container does not undo), and the Opus session starts at the first audio packet",
        ["matroska/compression-hides-compression.mka"] = "the container hands over no audio packet the Opus session can read (its frames are encrypted or compressed in a way the container does not undo), and the Opus session starts at the first audio packet",
        ["matroska/compression-hides-encryption.mka"] = "the container hands over no audio packet the Opus session can read (its frames are encrypted or compressed in a way the container does not undo), and the Opus session starts at the first audio packet",
        ["matroska/compression-private-bzlib.mka"] = "the container hands over no audio packet the Opus session can read (its frames are encrypted or compressed in a way the container does not undo), and the Opus session starts at the first audio packet",
        ["matroska/encoding-order.mka"] = "the container hands over no audio packet the Opus session can read (its frames are encrypted or compressed in a way the container does not undo), and the Opus session starts at the first audio packet",
        ["matroska/encrypted-3des-aes-settings.mka"] = "the container hands over no audio packet the Opus session can read (its frames are encrypted or compressed in a way the container does not undo), and the Opus session starts at the first audio packet",
        ["matroska/encrypted-3des.mka"] = "the container hands over no audio packet the Opus session can read (its frames are encrypted or compressed in a way the container does not undo), and the Opus session starts at the first audio packet",
        ["matroska/encrypted-cbc.mka"] = "the container hands over no audio packet the Opus session can read (its frames are encrypted or compressed in a way the container does not undo), and the Opus session starts at the first audio packet",
        ["matroska/encrypted-chain.mka"] = "the container hands over no audio packet the Opus session can read (its frames are encrypted or compressed in a way the container does not undo), and the Opus session starts at the first audio packet",
        ["matroska/encrypted-empty.mka"] = "the container hands over no audio packet the Opus session can read (its frames are encrypted or compressed in a way the container does not undo), and the Opus session starts at the first audio packet",
        ["matroska/encrypted-in-chain-middle.mka"] = "the container hands over no audio packet the Opus session can read (its frames are encrypted or compressed in a way the container does not undo), and the Opus session starts at the first audio packet",
        ["matroska/encrypted-next-encoding.mka"] = "the container hands over no audio packet the Opus session can read (its frames are encrypted or compressed in a way the container does not undo), and the Opus session starts at the first audio packet",
        ["matroska/encrypted-over-3des.mka"] = "the container hands over no audio packet the Opus session can read (its frames are encrypted or compressed in a way the container does not undo), and the Opus session starts at the first audio packet",
        ["matroska/encrypted-over-algorithm-none.mka"] = "the container hands over no audio packet the Opus session can read (its frames are encrypted or compressed in a way the container does not undo), and the Opus session starts at the first audio packet",
        ["matroska/encrypted-private.mka"] = "the container hands over no audio packet the Opus session can read (its frames are encrypted or compressed in a way the container does not undo), and the Opus session starts at the first audio packet",
        ["matroska/encrypted-track-timestamp-scale.mka"] = "the container hands over no audio packet the Opus session can read (its frames are encrypted or compressed in a way the container does not undo), and the Opus session starts at the first audio packet",
        ["matroska/encrypted-under-bzlib.mka"] = "the container hands over no audio packet the Opus session can read (its frames are encrypted or compressed in a way the container does not undo), and the Opus session starts at the first audio packet",
        ["matroska/encrypted.mka"] = "the container hands over no audio packet the Opus session can read (its frames are encrypted or compressed in a way the container does not undo), and the Opus session starts at the first audio packet",
        ["matroska/encryption-missing.mka"] = "the container hands over no audio packet the Opus session can read (its frames are encrypted or compressed in a way the container does not undo), and the Opus session starts at the first audio packet",
        ["matroska/same-order-aes-modes.mka"] = "the container hands over no audio packet the Opus session can read (its frames are encrypted or compressed in a way the container does not undo), and the Opus session starts at the first audio packet",
        ["matroska/same-order-encryption-and-stripping.mka"] = "the container hands over no audio packet the Opus session can read (its frames are encrypted or compressed in a way the container does not undo), and the Opus session starts at the first audio packet",
        ["matroska/same-order-over-encryption.mka"] = "the container hands over no audio packet the Opus session can read (its frames are encrypted or compressed in a way the container does not undo), and the Opus session starts at the first audio packet",
        ["matroska/same-order-stray-encryption.mka"] = "the container hands over no audio packet the Opus session can read (its frames are encrypted or compressed in a way the container does not undo), and the Opus session starts at the first audio packet",
        ["matroska/same-order-two-compressions.mka"] = "the container hands over no audio packet the Opus session can read (its frames are encrypted or compressed in a way the container does not undo), and the Opus session starts at the first audio packet",
        ["matroska/external-mkvmerge-zlib.mka"] = "the container hands over no audio frame the AC-3 session can read (its frames are compressed in a way the container does not undo), and the AC-3 session starts at the first frame",
        ["mp4/cenc-ac3.m4a"] = "the samples are encrypted, so the container hands over the header and no frame, and the AC-3 session starts at the first frame",
        ["mp4/ffmpeg-cenc-ac3.mp4"] = "the samples are encrypted, so the container hands over the header and no frame, and the AC-3 session starts at the first frame",
        ["mp4/cenc-dts.m4a"] = "the samples are encrypted, so the container hands over the header and no frame, and the DTS session starts at the first core frame",
        ["ac3/bsid-9.ac3"] = "a bit stream ID of 9, which A/52 does not define: only its header is read, so the stream is parsed and not decoded",
        ["ac3/bsid-10.ac3"] = "a bit stream ID of 10, which A/52 does not define: only its header is read, so the stream is parsed and not decoded",
        ["ogg/hydrogenaudio/07_invalid-identification_header_only.ogg"] = "the stream ends after its identification header, so there is no audio packet and no session starts",
        ["ogg/hydrogenaudio/11_invalid-opushead_only.opus"] = "the stream ends after its identification header, so there is no audio packet and no session starts",
        ["ogg/opus-head-invalid.opus"] = "an identification header the decoder refuses, so the stream is parsed and not decoded",
        ["mp4/ffmpeg-cenc-opus.mp4"] = "the samples are encrypted, so the container hands over the header and no audio packet, and the Opus session starts at the first audio packet",
        ["ogg/vorbis-header-layout.ogg"] = "a header libvorbis refuses (the comment header's framing bit), so the stream is parsed and not decoded",
        ["ogg/vorbis-ident-invalid.ogg"] = "an identification header libvorbis refuses, so the stream is parsed and not decoded",
        ["ogg/vorbis-setup-invalid.ogg"] = "a setup header libvorbis refuses, so the stream is parsed and not decoded",
        ["ogg/vorbis-setup-truncated.ogg"] = "a setup header cut short, which libvorbis refuses, so the stream is parsed and not decoded",
        ["alac/built-cookie-missing-mka.mka"] = "the track has no CodecPrivate, so the stream is the container's own and the codec parser reads no frame (alac.cookie-missing)",
        ["matroska/pcm-layouts-unsupported.mka"] = "the Audio element states no sample layout the PCM parser reads (matroska.pcm-layout-not-read), so the streams are the container's own and no session starts",
        ["matroska/track-fields.mka"] = "the PCM track states no BitDepth (matroska.pcm-layout-not-read), so its stream is the container's own and no session starts",
        ["matroska/external-mkvmerge-zlib-wavpack.mka"] = "the track's frames are compressed with zlib, which the parser cannot map back to the file (matroska.track-encoding-not-read), so the stream is the container's own and no session starts",
        ["matroska/aac-legacy-sbr-invalid-output.mka"] = "the track states no usable output sampling frequency (matroska.audio-fields), so the AAC parser gets no configuration (aac.no-configuration), the stream is the container's own and no session starts",
        ["mp4/cenc-mpeg-audio.m4a"] = "the samples are encrypted (mp4.samples-encrypted), so the container hands over no MPEG audio frame",
        ["mp4/ffmpeg-cenc-mp3.mp4"] = "the samples are encrypted (mp4.samples-encrypted), so the container hands over no MPEG audio frame",
        ["ogg/header-bad-mode.spx"] = "a header mode that decoders reject (speex.mode-invalid), so its frames are not read and the stream is parsed and not decoded",
        ["dts/exss-only-static-first-only.dts"] = "a DTS Express stream: an extension substream with no core frame, and the DTS session starts at the first core frame",
        ["dts/exss-only.dts"] = "a DTS Express stream: an extension substream with no core frame, and the DTS session starts at the first core frame",
        ["dts/exss-drc-late-static.dts"] = "a DTS Express stream: an extension substream with no core frame, and the DTS session starts at the first core frame",
        ["dts/exss-only-drc.dts"] = "a DTS Express stream: an extension substream with no core frame, and the DTS session starts at the first core frame",
        ["dts/zero-bytes-before-extension-substream.dts"] = "a DTS Express stream: an extension substream with no core frame (the zero byte before it ends its unit), and the DTS session starts at the first core frame",
        ["dts/xll-coded/16-bit-in-16.dts"] = LosslessWithoutCore,
        ["dts/xll-coded/16-bit-in-24.dts"] = LosslessWithoutCore,
        ["dts/xll-coded/20-bit-in-20.dts"] = LosslessWithoutCore,
        ["dts/xll-coded/20-bit-in-24.dts"] = LosslessWithoutCore,
        ["dts/xll-coded/5-1-96k.dts"] = LosslessWithoutCore,
        ["dts/xll-coded/7-1-two-sets.dts"] = LosslessWithoutCore,
        ["dts/xll-coded/adaptive-prediction.dts"] = LosslessWithoutCore,
        ["dts/xll-coded/band-crc-1.dts"] = LosslessWithoutCore,
        ["dts/xll-coded/band-crc-2.dts"] = LosslessWithoutCore,
        ["dts/xll-coded/band-crc-3.dts"] = LosslessWithoutCore,
        ["dts/xll-coded/band-crc-mismatch.dts"] = LosslessWithoutCore,
        ["dts/xll-coded/channel-order.dts"] = LosslessWithoutCore,
        ["dts/xll-coded/channel-order-invalid.dts"] = LosslessWithoutCore,
        ["dts/xll-coded/cut-last-unit.dts"] = LosslessWithoutCore,
        ["dts/xll-coded/fixed-prediction.dts"] = LosslessWithoutCore,
        ["dts/xll-coded/hybrid.dts"] = LosslessWithoutCore,
        ["dts/xll-coded/joint-first-segment.dts"] = LosslessWithoutCore,
        ["dts/xll-coded/linear.dts"] = LosslessWithoutCore,
        ["dts/xll-coded/lsb-adjustment.dts"] = LosslessWithoutCore,
        ["dts/xll-coded/lsb-crc-not-compared.dts"] = LosslessWithoutCore,
        ["dts/xll-coded/lsb-fixed-width.dts"] = LosslessWithoutCore,
        ["dts/xll-coded/lsb-widths.dts"] = LosslessWithoutCore,
        ["dts/xll-coded/mono-44k.dts"] = LosslessWithoutCore,
        ["dts/xll-coded/pairs.dts"] = LosslessWithoutCore,
        ["dts/xll-coded/parameter-reuse.dts"] = LosslessWithoutCore,
        ["dts/xll-coded/prediction-clip.dts"] = LosslessWithoutCore,
        ["dts/xll-coded/reflection-index-invalid.dts"] = LosslessWithoutCore,
        ["dts/xll-coded/rice.dts"] = LosslessWithoutCore,
        ["dts/xll-coded/segment-overrun.dts"] = LosslessWithoutCore,
        ["dts/xll-coded/segment-short.dts"] = LosslessWithoutCore,
        ["dts/xll-coded/segment-types.dts"] = LosslessWithoutCore,
        ["dts/xll-coded/two-sets-16-bit.dts"] = LosslessWithoutCore,
        ["aiff/built-chunk-id-invalid.aiff"] = NotDescribable,
        ["aiff/built-no-frames.aiff"] = NotDescribable,
        ["aiff/built-no-sound-data.aiff"] = NotDescribable,
        ["aiff/built-sample-size-zero.aiff"] = NotDescribable,
    };

    [Fact]
    public void Every_stream_of_a_registered_decoders_codec_starts_a_session_unless_its_container_did_not_hand_it_over()
    {
        Analyzer analyzer = Analyzer.CreateDefault();
        HashSet<string> registered = [.. DefaultParsers.Decoders.Select(d => d.Id)];
        // An mp3PRO stream states its core's codec name and takes its session from the MPEG audio streams' count, so its decoder has no codec name of its own here.
        Assert.Contains("mp3pro", registered);
        registered.Remove("mp3pro");
        // The same holds for MP3+V.
        Assert.Contains("mp3v", registered);
        registered.Remove("mp3v");
        // And for MP3 Surround.
        Assert.Contains("mp3surround", registered);
        registered.Remove("mp3surround");
        Assert.All(DecoderOfCodec.Values, id => Assert.Contains(id, registered));
        Assert.Equal(registered.Order(StringComparer.Ordinal), DecoderOfCodec.Values.Distinct().Order(StringComparer.Ordinal));

        var checkedStreams = new Dictionary<string, int>(StringComparer.Ordinal);
        var failures = new List<string>();
        foreach (string path in Directory.EnumerateFiles(Fixtures.FixtureDirectory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .Where(p => Path.GetExtension(p) is not (".json" or ".md" or ".txt" or ".py")))
        {
            string directory = Path.GetRelativePath(Fixtures.FixtureDirectory, Path.GetDirectoryName(path)!).Replace('\\', '/');
            if (SkippedFolders.Any(f => directory == f || directory.StartsWith(f + "/", StringComparison.Ordinal)))
            {
                continue;
            }

            Report report = analyzer.AnalyzeFile(path);

            // A container states the finding once for each stream it does not hand over, at the track's sample entry, which no node of
            // the stream's own covers: the findings are a budget of streams that may lack a session, not a pass for the whole file.
            int notAnalyzed = report.Findings.Count(f => f.Code.EndsWith(".codec-not-analyzed", StringComparison.Ordinal)
                || f.Code is "matroska.codec-private-missing" or "matroska.codec-private-invalid");
            var withoutSession = new List<string>();
            foreach (StreamInfo stream in report.Streams.Where(s => DecoderOfCodec.ContainsKey(s.Codec)))
            {
                string id = DecoderOfCodec[stream.Codec];
                string name = $"{directory}/{Path.GetFileName(path)}";
                if (stream.Verification is { Decoding: DecodeStatus.NotRequested })
                {
                    checkedStreams[id] = checkedStreams.GetValueOrDefault(id) + 1;
                }
                else if (!Excluded.ContainsKey(name))
                {
                    withoutSession.Add($"{name}: a {stream.Codec} stream has {(stream.Verification is null ? "no verification" : stream.Verification.Decoding.ToString())}");
                }
            }

            if (withoutSession.Count > notAnalyzed)
            {
                failures.AddRange(withoutSession);
            }

            // A stream that has a session under a codec name this test does not know would be skipped above: the map has to name it.
            failures.AddRange(report.Streams.Where(s => !DecoderOfCodec.ContainsKey(s.Codec) && s.Verification is { Decoding: DecodeStatus.NotRequested })
                .Select(s => $"{directory}/{Path.GetFileName(path)}: a {s.Codec} stream has a decoding session, but DecoderOfCodec has no entry for the codec"));
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));

        // An excluded fixture that now has a session would hide a regression in the list: it must still be one the test skips.
        foreach (string name in Excluded.Keys.Where(n => !Mixed.Contains(n)))
        {
            Report report = analyzer.AnalyzeFile(Path.Combine(Fixtures.FixtureDirectory, name));
            Assert.DoesNotContain(report.Streams, s => DecoderOfCodec.ContainsKey(s.Codec) && s.Verification is not null);
        }

        // Every registered decoder was seen on streams of its own: the test would pass vacuously on a codec name that no stream has.
        foreach (string id in registered)
        {
            Assert.True(checkedStreams.GetValueOrDefault(id) > 0, $"No fixture stream of the decoder {id} was found.");
        }
    }

    // The fixtures the design names, whose streams have a decoder that the analysis never starts: a FLAC stream in MP4, which the container does not
    // hand to its codec's parser.
    [Theory]
    [InlineData("mp4/ffmpeg-cenc-flac.mp4", "FLAC")]
    public void A_stream_the_container_does_not_hand_over_has_no_verification_and_a_finding_says_why(string name, string codec)
    {
        Report report = Analyzer.CreateDefault().AnalyzeFile(Path.Combine(Fixtures.FixtureDirectory, name));
        StreamInfo stream = Assert.Single(report.Streams, s => s.Codec == codec);
        Assert.Null(stream.Verification);
        Assert.Contains(report.Findings, f => f.Code.EndsWith(".codec-not-analyzed", StringComparison.Ordinal));
    }

    // Matroska hands these codecs to their parsers: the stream has a session and no finding says it was not analyzed.
    [Theory]
    [InlineData("matroska/external-ffmpeg-flac.mka", "FLAC")]
    [InlineData("matroska/external-ffmpeg-truehd.mka", "Dolby TrueHD")]
    [InlineData("matroska/external-ffmpeg-wavpack.mka", "WavPack lossless")]
    [InlineData("matroska/external-ffmpeg-mlp-51.mka", "MLP")]
    public void A_stream_matroska_hands_over_has_a_session(string name, string codec)
    {
        Report report = Analyzer.CreateDefault().AnalyzeFile(Path.Combine(Fixtures.FixtureDirectory, name));
        StreamInfo stream = Assert.Single(report.Streams, s => s.Codec == codec);
        Assert.NotNull(stream.Verification);
        Assert.DoesNotContain(report.Findings, f => f.Code.EndsWith(".codec-not-analyzed", StringComparison.Ordinal));
    }
}
