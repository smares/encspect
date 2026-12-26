using Encspect.Core;

namespace Encspect.Formats.Aac;

// Two traits of Fraunhofer's FDK encoders, seen in the streams of fdkaac 1.0.0 with fdk-aac 2.0.2 to 3.0.0 and of fdk-aac 3.0.0's xHE-AAC encoder (FFmpeg 9.1 and the library's
// example program), and in EZ CD Audio Converter 14.1.0's "FDK" AAC encoder; no source of the encoders was read. Neither names a version.
//
// The AAC encoder (AAC-LC, and the core of HE-AAC and HE-AAC v2) writes a Kaiser-Bessel derived window in every only long and long stop window and a sine window in every long
// start and eight short one (the LFE channel left out), no EXT_FILL payload, and either pads with EXT_FILL_DATA or codes a silent channel as the bands 0 to 4 in codebook 0 with a
// global_gain of 160. The window shapes alone fit other encoders too, so neither part names anything by itself; a variable bitrate file without silence has neither and is not named.
//
// The xHE-AAC encoder's UsacConfig holds an audio pre-roll element, a DRC element, one single channel or channel pair element and a fill element, and its DRC element's
// uniDrcConfig() is the same bytes for every bitrate and mode, one for mono and one for stereo (four DRC sets, and a downmix to mono for stereo). Another application that turns
// DRC off (EZ CD) leaves a stream that is not named.
internal static class FdkEncoder
{
    public const string AacName = "Fraunhofer FDK AAC encoder (fdk-aac)";

    public const string XheName = "Fraunhofer FDK xHE-AAC encoder (libfdk-xhe-aac)";

    public const int SilentGain = 160;

    public const int SilentBands = 5;

    // The EXT_FILL_DATA payloads that name the encoder's constant bitrate padding.
    public const int MinimumFillData = 10;

    private const int FillType = 0;

    private const int FillDataType = 1;

    private static readonly byte[] StereoDrcConfig = Convert.FromHexString(
        "00000124b66810204060b5c880209020809080009fc0180011080055fc0180c2819080081ff200602860842002064006020000");

    private static readonly byte[] MonoDrcConfig = Convert.FromHexString(
        "000000a4b264880209020809080009fc0100221000abf80230a064200207fc801143042100103200220000");

    // Whether a channel stream's window_shape (1 Kaiser-Bessel derived) is the one the encoder writes for its window_sequence: derived in only long (0) and long stop (3), sine in
    // long start (1) and eight short (2).
    public static bool IsShape(int sequence, int shape) => shape == (sequence is 0 or 3 ? 1 : 0);

    public static int DrcChannels(ReadOnlySpan<byte> config) => config.SequenceEqual(StereoDrcConfig) ? 2 : config.SequenceEqual(MonoDrcConfig) ? 1 : 0;

    public static bool IsAacLayout(CodingTally tally) =>
        tally is { FdkShapedStreams: > 0, OtherShapedStreams: 0 } && tally.Extensions[FillType] == 0
        && (tally.Extensions[FillDataType] >= MinimumFillData || tally.FdkSilentStreams > 0);

    public static bool IsXheLayout(UsacLayout usac) =>
        usac.Elements is
        [
            { Kind: "EXT", ExtensionType: 3 },
            { Kind: "EXT", ExtensionType: 4, HasDefaultLength: true, DefaultLength: 2 } drc,
            { Kind: "SCE" or "CPE" } channel,
            { Kind: "EXT", ExtensionType: 0 },
        ]
        && drc.FdkDrcChannels == channel.Channels;

    // What the AAC rule saw, for the Encoder node's evidence.
    public static string AacEvidence(CodingTally tally)
    {
        string padding = tally.Extensions[FillDataType] >= MinimumFillData
            ? $"{tally.Extensions[FillDataType]} fill elements pad with EXT_FILL_DATA"
            : $"{Counts.Of(tally.FdkSilentStreams, "silent channel stream", "silent channel streams")} code bands 0 to 4 in codebook 0 with global gain {SilentGain}";
        return $"The {Counts.Of(tally.FdkShapedStreams, "channel stream", "channel streams")} outside LFE elements have the window shapes the FDK AAC encoder writes "
            + $"(Kaiser-Bessel derived in only long and long stop windows, sine in long start and eight short ones), no fill element holds an EXT_FILL payload, and {padding}";
    }
}
