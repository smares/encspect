using Encspect.Core;

namespace Encspect.Host;

// What a front end asks of decoding (AnalysisOptions.Decoding): every stream whose codec has a decoder is decoded while
// it is read, and the checksums over its decoded audio are compared. See docs/design/decoders.md.
public sealed class DecodeOptions
{
    // The default work budget is the larger of this and the bytes of the units handed to the sessions, each times the
    // IDecoder.WorkPerInputByte of its own session's decoder (DecodeWork.DefaultPerInputByte unless a decoder says otherwise).
    public const long MinimumWork = 1L << 35;

    // Stops decoding only: the structure analysis carries on, and the report says how far decoding got
    // (decode.stopped). AnalysisOptions.CancellationToken still cancels the whole analysis.
    public CancellationToken Stop { get; init; }

    // Where each decoded stream's PCM goes, asked once per stream before its first block; null, or a null return,
    // only checks. An exception from it or from the sink it returns ends the decoding and makes Analyze throw it once
    // the format parser has returned.
    public Func<DecodedStream, IPcmSink?>? Output { get; init; }

    // Whether the sink Output returns gets the blocks of a DSD stream (SampleFormat.Dsd: bytes of eight 1-bit samples). Off (the default): it gets none, and
    // Output is not asked for such a stream, so a sink written for PCM never sees a format it does not know; the measurements read the DSD either way. A
    // sink that sets it must take the format or throw (which ends the decoding as any sink failure does). See docs/design/dsd-to-pcm.md.
    public bool WriteDsd { get; init; }

    // The analysis's work budget in work units (DecodeWork), shared by all its sessions; null for the default (see
    // MinimumWork). Tests and the fuzzer lower it. An option of the call, not a setting.
    public long? MaxWork { get; init; }

    // Null (the default): nothing is measured. Set: every decoded stream is measured as it is decoded, and the figures go to
    // StreamInfo.Measurements. Measuring needs decoding, so a caller sets AnalysisOptions.Decoding to measure; it also compares the
    // checksums over decoded audio, as without measuring. See docs/design/spectral-analysis.md.
    public MeasureOptions? Measure { get; init; }
}

// The stream a front end's sink is asked for: the codec ID the parser started the session with, the parser's node of the
// stream (DecodeSetup.Stream) and the PCM the decoder will write.
public sealed record DecodedStream(string CodecId, Node Stream, PcmFormat Format);
