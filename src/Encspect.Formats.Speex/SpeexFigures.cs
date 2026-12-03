using System.Runtime.CompilerServices;

namespace Encspect.Formats.Speex;

// What the coding graphs read of a frame's parameters (SpeexLayout, as SpeexSyntax read them), one byte each, which every parameter fits in (7 bits at most). The
// indexes of the narrowband layer's LSP quantizer lie by the codebook they pick from (FigureLayout.Lsp), so a low-rate frame's three indexes sit at the slots of
// the first, the first lower half and the first upper half codebooks.
[InlineArray(FigureLayout.Size)]
internal struct FrameFigures
{
    private byte _first;
}

internal static class FigureLayout
{
    public const int Size = 32;

    // The five narrowband LSP codebooks, in the order of the full quantizer: the first stage, the first and second lower half, the first and second upper half.
    public const int Lsp = 0;

    public const int LspStages = 5;

    public const int WidebandLsp = 5;

    public const int UltraWidebandLsp = 7;

    public const int OpenLoopPitch = 9;

    public const int OpenLoopGain = 10;

    // The four subframes of each, in order.
    public const int SubframePitch = 11;

    public const int PitchGain = 15;

    public const int GainCorrection = 19;

    public const int WidebandGain = 23;

    public const int UltraWidebandGain = 27;

    // The lowest pitch lag a narrowband layer codes, in samples (libspeex 1.2.1, nb_celp.c: PITCH_START).
    public const int PitchStart = 17;

    // The slots the three indexes of the low-rate quantizer fill (lsp_unquant_lbr: the first stage, the first lower half and the first upper half).
    private static ReadOnlySpan<int> LowRateSlots => [0, 1, 3];

    public static FrameFigures Of(ReadOnlySpan<int> parameters, FrameRecord frame)
    {
        FrameFigures figures = default;
        Span<byte> bytes = figures;
        int submode = frame.Narrowband;
        if (submode != 0)
        {
            ReadOnlySpan<int> layer = parameters.Slice(SpeexLayout.Narrowband);
            int indexes = SpeexSyntax.LspIndexes(submode);
            for (int i = 0; i < indexes; i++)
            {
                bytes[Lsp + (indexes == 3 ? LowRateSlots[i] : i)] = (byte)layer[SpeexLayout.NarrowbandLsp + i];
            }

            bytes[OpenLoopPitch] = (byte)layer[SpeexLayout.OpenLoopPitch];
            bytes[OpenLoopGain] = (byte)layer[SpeexLayout.OpenLoopGain];
            for (int sub = 0; sub < SpeexSyntax.SubframesPerFrame; sub++)
            {
                ReadOnlySpan<int> f = layer.Slice(SpeexLayout.NarrowbandSubframes + (sub * SpeexLayout.NarrowbandSubframe), SpeexLayout.NarrowbandSubframe);
                bytes[SubframePitch + sub] = (byte)f[SpeexLayout.SubframePitch];
                bytes[PitchGain + sub] = (byte)f[SpeexLayout.SubframePitchGain];
                bytes[GainCorrection + sub] = (byte)f[SpeexLayout.SubframeGain];
            }
        }

        High(bytes, parameters.Slice(SpeexLayout.Wideband), frame.Wideband, WidebandLsp, WidebandGain);
        High(bytes, parameters.Slice(SpeexLayout.UltraWideband), frame.UltraWideband, UltraWidebandLsp, UltraWidebandGain);
        return figures;
    }

    private static void High(Span<byte> bytes, ReadOnlySpan<int> layer, int submode, int lsp, int gain)
    {
        if (submode is FrameRecord.Absent or 0)
        {
            return;
        }

        bytes[lsp] = (byte)layer[SpeexLayout.HighLsp];
        bytes[lsp + 1] = (byte)layer[SpeexLayout.HighLsp + 1];
        for (int sub = 0; sub < SpeexSyntax.SubframesPerFrame; sub++)
        {
            bytes[gain + sub] = (byte)layer[SpeexLayout.HighSubframes + (sub * SpeexLayout.HighSubframe)];
        }
    }

    // Whether a frame holds the LSP stage: a slot of the narrowband layer's five, or a wideband (layer 1) or ultra-wideband (layer 2) stage.
    public static bool HasStage(FrameRecord frame, LspStage stage) => stage.Layer switch
    {
        0 => SpeexSyntax.LspIndexes(frame.Narrowband) is var n && n != 0 && (n == 5 || stage.Slot is 0 or 1 or 3),
        1 => frame.Wideband is not (FrameRecord.Absent or 0),
        _ => frame.UltraWideband is not (FrameRecord.Absent or 0),
    };
}

// One of the nine LSP codebooks a frame's indexes pick from: the layer, the slot of the frame's figures and what the series says.
internal sealed record LspStage(int Layer, int Slot, string Name, string Description);

internal static class LspStages
{
    public static readonly LspStage[] All =
    [
        new(0, 0, "Narrowband Line Spectral Pairs, First Stage", SeriesText.NarrowbandLspFirst),
        new(0, 1, "Narrowband Line Spectral Pairs, Lower Half 1", SeriesText.NarrowbandLspLow1),
        new(0, 2, "Narrowband Line Spectral Pairs, Lower Half 2", SeriesText.NarrowbandLspLow2),
        new(0, 3, "Narrowband Line Spectral Pairs, Upper Half 1", SeriesText.NarrowbandLspHigh1),
        new(0, 4, "Narrowband Line Spectral Pairs, Upper Half 2", SeriesText.NarrowbandLspHigh2),
        new(1, 0, "Wideband Line Spectral Pairs, Stage 1", SeriesText.WidebandLsp1),
        new(1, 1, "Wideband Line Spectral Pairs, Stage 2", SeriesText.WidebandLsp2),
        new(2, 0, "Ultra-Wideband Line Spectral Pairs, Stage 1", SeriesText.UltraWidebandLsp1),
        new(2, 1, "Ultra-Wideband Line Spectral Pairs, Stage 2", SeriesText.UltraWidebandLsp2),
    ];

    // The byte of the frame's figures that holds the stage's index.
    public static int ByteOf(LspStage stage) => stage.Layer switch
    {
        0 => FigureLayout.Lsp + stage.Slot,
        1 => FigureLayout.WidebandLsp + stage.Slot,
        _ => FigureLayout.UltraWidebandLsp + stage.Slot,
    };
}

// One in-band stereo request (code 9) before a frame: the packet it came in and its bits as the walk keeps them (SpeexLayout.Stereo).
internal readonly record struct StereoRequest(int Packet, ushort Code);
