using Encspect.Core;
using Encspect.Formats.Aac;
using Encspect.Formats.Ac3;
using Encspect.Formats.Aiff;
using Encspect.Formats.Alac;
using Encspect.Formats.Asf;
using Encspect.Formats.Dts;
using Encspect.Formats.DtsHd;
using Encspect.Formats.Flac;
using Encspect.Formats.Matroska;
using Encspect.Formats.MonkeysAudio;
using Encspect.Formats.Mp4;
using Encspect.Formats.MpegAudio;
using Encspect.Formats.Musepack;
using Encspect.Formats.Ogg;
using Encspect.Formats.OptimFrog;
using Encspect.Formats.Opus;
using Encspect.Formats.Speex;
using Encspect.Formats.Tak;
using Encspect.Formats.TrueHd;
using Encspect.Formats.Tta;
using Encspect.Formats.Vorbis;
using Encspect.Formats.Wav;
using Encspect.Formats.WavPack;
using Encspect.Formats.Wma;
using Encspect.Tags.Ape;
using Encspect.Tags.Id3;
using Encspect.Tags.Lyrics3;
using Encspect.Tags.VorbisComment;

namespace Encspect.Host;

public static class DefaultParsers
{
    // The order is the evaluation order at each anchor (docs/tags/README.md, "Evaluation order
    // and ownership"): APE, Lyrics3, ID3v2 found through its footer, then ID3v1. ID3v1 has
    // almost nothing to validate, so it goes after the others; otherwise a "TAG" at EOF-128 inside
    // a validated APE or appended ID3v2.4 tag would be claimed as an ID3v1 tag. The Enhanced TAG
    // has only a 4-byte signature and goes last for the same reason.
    public static IReadOnlyList<ITagParser> Tags { get; } =
    [
        new ApeTagParser(),
        new Lyrics3TagParser(),
        new Id3v2TagParser(),
        new Id3v1TagParser(),
        new Id3v1EnhancedTagParser(),

        // Never found in a file, only where a container or codec says one is (ParseTag).
        new VorbisCommentTagParser(),
    ];

    private static readonly MpegAudioParser Mpeg = new();

    // The host takes the format whose sniff has the best evidence: the highest class, then the
    // earliest start of the matched structure, then the most checksum-verified frames, then the most
    // consistent frames (SniffResult.Compare; docs/architecture.md, "Ranking"). The order of this list only
    // breaks a tie in all four, which the report names as format.ambiguous, so no format depends on
    // its place here.
    public static IReadOnlyList<IFormatParser> Formats { get; } = [Mpeg, new Mp4Parser(), new RawAacParser(), new LoasParser(), new OggParser(), new MusepackParser(), new Ac3Parser(), new AsfParser(), new WavPackParser(), new DtsParser(), new DtsHdParser(), new FlacParser(), new MonkeysAudioParser(), new OptimFrogParser(), new TakParser(), new TtaParser(), new TrueHdParser(), new MatroskaParser(), new WavParser(), new Wave64Parser(), new AiffParser(), new MpegExtensionParser(), new DccStudioParser()];

    // The codecs containers hand their payloads to, by ID: MPEG audio in WAV and MP4, AAC in MP4 and, as ADTS frames, in WAV bursts,
    // Speex in Ogg, Vorbis and Opus in Ogg and Matroska, AC-3, E-AC-3 and DTS in MP4 and Matroska, AAC in Matroska, FLAC in Ogg and Matroska, WavPack, TTA and ALAC in Matroska, ALAC in MP4, Windows Media Audio in ASF, Dolby TrueHD and MLP in Matroska and MP4, FLAC in MP4, and PCM samples in MP4 and Matroska (the codec "pcm-samples").
    public static IReadOnlyList<ICodecParser> Codecs { get; } =
        [Mpeg, new AacCodecParser(), new AdtsPacketParser(), new SpeexParser(), new VorbisParser(), new OpusParser(), new Ac3CodecParser(Ac3CodecParser.Ac3), new Ac3CodecParser(Ac3CodecParser.Eac3), new WmaStandardParser(), new WmaProParser(), new WmaLosslessParser(), new WmaVoiceParser(), new DtsCodecParser(), new FlacCodecParser(), new WavPackCodecParser(), new TtaCodecParser(), new AlacCodecParser(), TrueHdCodecParser.TrueHd, TrueHdCodecParser.Mlp, new PcmCodecParser()];

    // The decoders of the codecs the formats above read, by the same IDs the parsers start their sessions with. Each
    // lives in its format's project; a format without one is not listed, and its streams report that no decoder exists.
    public static IReadOnlyList<IDecoder> Decoders { get; } = [new Encspect.Formats.Flac.Decoding.FlacDecoder(), new Encspect.Formats.WavPack.Decoding.WavPackDecoder(), new Encspect.Formats.MonkeysAudio.Decoding.MonkeysAudioDecoder(), new Encspect.Formats.Alac.Decoding.AlacDecoder(), new Encspect.Formats.Tta.Decoding.TtaDecoder(), new Encspect.Formats.Tak.Decoding.Lossless.TakDecoder(), Encspect.Formats.TrueHd.Decoding.TrueHdDecoder.TrueHd, Encspect.Formats.TrueHd.Decoding.TrueHdDecoder.Mlp, new Encspect.Formats.Wav.Decoding.PcmDecoder(), new Encspect.Formats.Wav.Decoding.AdpcmDecoder(), new Encspect.Formats.Wav.Decoding.Gsm610Decoder(), new Encspect.Formats.MpegAudio.Decoding.MpegDecoder(), new Encspect.Formats.MpegAudio.Decoding.Mp3ProDecoder(), new Encspect.Formats.MpegAudio.Decoding.PlusVDecoder(), new Encspect.Formats.MpegAudio.Decoding.Lossless.Mp3HdDecoder(), new Encspect.Formats.MpegAudio.Decoding.SurroundDecoder(), new Encspect.Formats.MpegAudio.Decoding.MultilingualDecoder(), new Encspect.Formats.Vorbis.Decoding.VorbisDecoder(), new Encspect.Formats.Opus.Decoding.OpusDecoder(), new Encspect.Formats.Musepack.Decoding.MusepackDecoder(), new Encspect.Formats.Speex.Decoding.SpeexDecoder(), new Encspect.Formats.Dts.Decoding.DtsDecoder(), new Encspect.Formats.Dts.Decoding.Lossless.XllDecoder(), new Encspect.Formats.Ac3.Decoding.Ac3Decoder(), new Encspect.Formats.Ac3.Decoding.Eac3Decoder(), new Encspect.Formats.Aac.Decoding.AacDecoder(), new Encspect.Formats.Aac.Decoding.UsacDecoder(), new Encspect.Formats.Wma.Decoding.WmaStandardDecoder(), new Encspect.Formats.Wma.Decoding.WmaProDecoder(), new Encspect.Formats.Wma.Decoding.Lossless.WmaLosslessDecoder(), new Encspect.Formats.Wma.Decoding.WmaVoiceDecoder()];
}
