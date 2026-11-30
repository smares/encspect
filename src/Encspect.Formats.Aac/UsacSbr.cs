using Encspect.Core;
using System.Globalization;

namespace Encspect.Formats.Aac;

// The SBR data of USAC's enhanced SBR (ISO/IEC 23003-3 7.5; libxaac ixheaacd_sbr_read_sce, ixheaacd_sbr_read_cpe and ixheaacd_sbr_read_pvc_sce, Apache License 2.0): the standard
// SBR syntax of a single channel or channel pair element, without the reserved bits and the extension, with the harmonic patching fields, the time-differential flags left out where the
// unit is independent, the inter-TES flags after each envelope and, where bs_pvc_mode is above 0, the single channel element's predictive vector coding of the envelope.
internal static partial class Sbr
{
    // What ReadUsac states of a payload in its figures: the figures of ReadData for the frame class and envelope count of each channel, and from index 4 the USAC ones.
    public const int FigureUsacPvc = 4;
    public const int FigureUsacInterTes = 5;
    public const int FigureUsacEnvelopes = 6;
    public const int FigureUsacHarmonic = 7;

    // The frame class a predictive vector coding frame is counted under, after the four classes of the grid.
    public const int FrameClassPvc = 4;

    // The envelope grid of one channel as the data after it needs it: the frame class (0 to 3, FrameClassPvc for a PVC frame), the envelopes and noise floors, the frequency resolution
    // of each envelope (a bit each) and the coding direction of each envelope and noise floor (a bit each, set for time).
    private struct UsacGridState
    {
        public int FrameClass;
        public int Envelopes;
        public int Noises;
        public int AmpRes;
        public int Resolutions;
        public int EnvelopeTime;
        public int NoiseTime;
    }

    internal static Action<string>? Trace;

    private static readonly int[] UsacPointerBits = [1, 2, 2, 3, 3, 3, 3];

    public static string? ReadUsac(ref AacBits bits, SbrHeader header, bool pair, bool harmonic, bool interTes, bool independent, scoped Span<int> figures)
    {
        SbrBands bands = header.Bands!.Value;
        Span<UsacGridState> grids = stackalloc UsacGridState[2];
        int interTesCount = 0;
        int harmonicMode = -1;
        string? error;
        figures[FigureUsacPvc] = 0;
        figures[FigureFrameClass + 2] = -1;
        figures[FigureEnvelopes + 2] = -1;
        if (!pair && header.PvcMode != 0)
        {
            figures[FigureUsacPvc] = 1;
            if (harmonic)
            {
                harmonicMode = PatchingFields(ref bits);
            }

            int position = (int)bits.Read(4);
            if (bits.ReadBit() && bits.Read(2) + 1 > 3)
            {
                return "an SBR frame whose bs_var_len is beyond 3";
            }

            grids[0].Noises = position == 0 ? 1 : 2;
            grids[0].NoiseTime = ReadDirections(ref bits, independent, 0, grids[0].Noises);
            bits.Skip(2 * bands.Noise);
            if ((error = PvcEnvelope(ref bits, header.PvcMode, independent)) is not null)
            {
                return error;
            }

            Noise(ref bits, bands, grids[0].Noises, grids[0].NoiseTime, false);
            if (bits.ReadBit())
            {
                bits.Skip(bands.High);
                if (bits.ReadBit())
                {
                    bits.Skip(5);
                }
            }

            figures[FigureFrameClass] = FrameClassPvc;
            figures[FigureEnvelopes] = grids[0].Noises;
            grids[0].Envelopes = grids[0].Noises;
        }
        else if (!pair)
        {
            if (harmonic)
            {
                harmonicMode = PatchingFields(ref bits);
            }

            if ((error = UsacGrid(ref bits, ref grids[0], header.AmpRes)) is not null)
            {
                return error;
            }

            Trace?.Invoke($"R grid-end {bits.Original} class {grids[0].FrameClass} env {grids[0].Envelopes} noise {grids[0].Noises}");
            grids[0].EnvelopeTime = ReadDirections(ref bits, independent, 0, grids[0].Envelopes);
            grids[0].NoiseTime = ReadDirections(ref bits, independent, 0, grids[0].Noises);
            Trace?.Invoke($"R dtdf-end {bits.Original}");
            bits.Skip(2 * bands.Noise);
            Trace?.Invoke($"R invf-end {bits.Original}");
            UsacEnvelope(ref bits, bands, false, grids[0], interTes, ref interTesCount);
            Trace?.Invoke($"R env-end {bits.Original}");
            Noise(ref bits, bands, grids[0].Noises, grids[0].NoiseTime, false);
            Trace?.Invoke($"R noise-end {bits.Original}");
            Harmonics(ref bits, bands);
            figures[FigureFrameClass] = grids[0].FrameClass;
            figures[FigureEnvelopes] = grids[0].Envelopes;
        }
        else
        {
            bool coupled = bits.ReadBit();
            if (harmonic)
            {
                harmonicMode = PatchingFields(ref bits);
                if (!coupled)
                {
                    PatchingFields(ref bits);
                }
            }

            if ((error = UsacGrid(ref bits, ref grids[0], header.AmpRes)) is not null)
            {
                return error;
            }

            if (coupled)
            {
                grids[1] = grids[0];
            }
            else if ((error = UsacGrid(ref bits, ref grids[1], header.AmpRes)) is not null)
            {
                return error;
            }

            for (int c = 0; c < 2; c++)
            {
                grids[c].EnvelopeTime = ReadDirections(ref bits, independent, 0, grids[c].Envelopes);
                grids[c].NoiseTime = ReadDirections(ref bits, independent, 0, grids[c].Noises);
            }

            bits.Skip(2 * bands.Noise * (coupled ? 1 : 2));
            if (coupled)
            {
                UsacEnvelope(ref bits, bands, false, grids[0], interTes, ref interTesCount);
                Noise(ref bits, bands, grids[0].Noises, grids[0].NoiseTime, false);
                UsacEnvelope(ref bits, bands, true, grids[1], interTes, ref interTesCount);
                Noise(ref bits, bands, grids[1].Noises, grids[1].NoiseTime, true);
            }
            else
            {
                UsacEnvelope(ref bits, bands, false, grids[0], interTes, ref interTesCount);
                UsacEnvelope(ref bits, bands, false, grids[1], interTes, ref interTesCount);
                Noise(ref bits, bands, grids[0].Noises, grids[0].NoiseTime, false);
                Noise(ref bits, bands, grids[1].Noises, grids[1].NoiseTime, false);
            }

            Harmonics(ref bits, bands);
            Harmonics(ref bits, bands);
            figures[FigureFrameClass] = grids[0].FrameClass;
            figures[FigureEnvelopes] = grids[0].Envelopes;
            figures[FigureFrameClass + 2] = grids[1].FrameClass;
            figures[FigureEnvelopes + 2] = grids[1].Envelopes;
        }

        figures[FigureUsacInterTes] = interTesCount;
        figures[FigureUsacEnvelopes] = grids[0].Envelopes + (pair ? grids[1].Envelopes : 0);
        figures[FigureUsacHarmonic] = harmonicMode;
        return null;
    }

    // sbr_grid of USAC (ixheaacd_sbr_time_freq_grid_info): the frame class, the envelope count (up to 8), the borders and the frequency resolution of each envelope. The borders are read and
    // not checked against the frame.
    private static string? UsacGrid(ref AacBits bits, ref UsacGridState grid, int ampRes)
    {
        grid.AmpRes = ampRes;
        grid.FrameClass = (int)bits.Read(2);
        int count;
        switch (grid.FrameClass)
        {
            case 0:
                count = 1 << (int)bits.Read(2);
                if (count == 1)
                {
                    grid.AmpRes = 0;
                }

                grid.Resolutions = bits.ReadBit() ? (1 << count) - 1 : 0;
                break;
            case 1:
            case 2:
                {
                    bits.Skip(2);
                    int relative = (int)bits.Read(2);
                    count = relative + 1;
                    bits.Skip(2 * relative);
                    int pointer = (int)bits.Read(UsacPointerBits[relative]);
                    if (pointer > count)
                    {
                        return string.Create(CultureInfo.InvariantCulture, $"bs_pointer {pointer} that points past the {Counts.Of(count, "envelope", "envelopes")} of the SBR frame");
                    }

                    // A FIXVAR frame sends the frequency resolution of its last envelope first.
                    grid.Resolutions = 0;
                    for (int k = 0; k < count; k++)
                    {
                        grid.Resolutions |= (bits.ReadBit() ? 1 : 0) << (grid.FrameClass == 1 ? count - 1 - k : k);
                    }

                    break;
                }

            default:
                {
                    bits.Skip(4);
                    int leadBorders = (int)bits.Read(2);
                    int trailBorders = (int)bits.Read(2);
                    count = leadBorders + trailBorders + 1;
                    bits.Skip(2 * (leadBorders + trailBorders));
                    int pointer = (int)bits.Read(UsacPointerBits[leadBorders + trailBorders]);
                    if (pointer > count)
                    {
                        return string.Create(CultureInfo.InvariantCulture, $"bs_pointer {pointer} that points past the {Counts.Of(count, "envelope", "envelopes")} of the SBR frame");
                    }

                    grid.Resolutions = 0;
                    for (int k = 0; k < count; k++)
                    {
                        grid.Resolutions |= (bits.ReadBit() ? 1 : 0) << k;
                    }

                    break;
                }
        }

        grid.Envelopes = count;
        grid.Noises = count > 1 ? 2 : 1;
        return null;
    }

    // The coding direction bits of count envelopes or noise floors: the first is across frequency, and unsent, where the unit is independent.
    private static int ReadDirections(ref AacBits bits, bool independent, int channel, int count)
    {
        _ = channel;
        int directions = 0;
        for (int e = 0; e < count; e++)
        {
            if (!(e == 0 && independent) && bits.ReadBit())
            {
                directions |= 1 << e;
            }
        }

        return directions;
    }

    // sbr_envelope with USAC's inter-TES flag after each envelope's data: bs_temp_shape and, if set, bs_inter_temp_shape_mode of 2 bits.
    private static void UsacEnvelope(ref AacBits bits, SbrBands bands, bool balance, in UsacGridState grid, bool interTes, ref int interTesCount)
    {
        bool coarse = grid.AmpRes != 0;
        int startBits = balance ? (coarse ? 5 : 6) : (coarse ? 6 : 7);
        Huffman time = balance ? (coarse ? Codebooks.SbrBalance30Time : Codebooks.SbrBalance15Time) : (coarse ? Codebooks.SbrEnvelope30Time : Codebooks.SbrEnvelope15Time);
        Huffman frequency = balance ? (coarse ? Codebooks.SbrBalance30Frequency : Codebooks.SbrBalance15Frequency)
            : (coarse ? Codebooks.SbrEnvelope30Frequency : Codebooks.SbrEnvelope15Frequency);
        for (int e = 0; e < grid.Envelopes; e++)
        {
            int count = ((grid.Resolutions >> e) & 1) != 0 ? bands.High : bands.Low;
            if (((grid.EnvelopeTime >> e) & 1) == 0)
            {
                bits.Skip(startBits);
                for (int band = 1; band < count; band++)
                {
                    frequency.Decode(ref bits);
                }
            }
            else
            {
                for (int band = 0; band < count; band++)
                {
                    time.Decode(ref bits);
                }
            }

            if (interTes && bits.ReadBit())
            {
                bits.Skip(2);
                interTesCount++;
            }
        }
    }

    private static void Noise(ref AacBits bits, SbrBands bands, int noises, int directions, bool balance)
    {
        Huffman time = balance ? Codebooks.SbrNoiseBalanceTime : Codebooks.SbrNoiseTime;
        Huffman frequency = balance ? Codebooks.SbrBalance30Frequency : Codebooks.SbrEnvelope30Frequency;
        for (int n = 0; n < noises; n++)
        {
            if (((directions >> n) & 1) == 0)
            {
                bits.Skip(5);
                for (int band = 1; band < bands.Noise; band++)
                {
                    frequency.Decode(ref bits);
                }
            }
            else
            {
                for (int band = 0; band < bands.Noise; band++)
                {
                    time.Decode(ref bits);
                }
            }
        }
    }

    // bs_add_harmonic_flag and its flag for each high resolution band.
    private static void Harmonics(ref AacBits bits, SbrBands bands)
    {
        if (bits.ReadBit())
        {
            bits.Skip(bands.High);
        }
    }

    // sbr_patching_mode and, for the harmonic transposer (mode 0), the oversampling and pitch-in-bins fields; returns the mode.
    private static int PatchingFields(ref AacBits bits)
    {
        int mode = (int)bits.Read(1);
        if (mode == 0)
        {
            bits.Skip(1);
            if (bits.ReadBit())
            {
                bits.Skip(7);
            }
        }

        return mode;
    }

    // pvc_envelope (ixheaacd_read_esbr_pvc_envelope): the division mode, the noise mode and the prediction filter ids, which a mode of up to 3 gives by run lengths and the others by a
    // flag per fixed-length group of time slots.
    private static string? PvcEnvelope(ref AacBits bits, int pvcMode, bool independent)
    {
        int divisionMode = (int)bits.Read(3);
        bits.Skip(1);
        int idBits = pvcMode == 3 ? 0 : 7;
        if (divisionMode <= 3)
        {
            if (!independent && bits.ReadBit())
            {
            }
            else
            {
                bits.Skip(idBits);
            }

            int sum = 0;
            int k = 1;
            for (int i = 0; i < divisionMode; i++)
            {
                int lengthBits = sum >= 13 ? 1 : sum >= 11 ? 2 : sum >= 7 ? 3 : 4;
                int length = (int)bits.Read(lengthBits) + 1;
                sum += length;
                if (k + length - 1 > 16)
                {
                    return string.Create(CultureInfo.InvariantCulture, $"an SBR frame whose PVC time slot runs reach beyond the 16 slots of a frame");
                }

                k += length;
                bits.Skip(idBits);
            }

            return null;
        }

        int groups = divisionMode switch { 4 => 2, 5 => 4, 6 => 8, _ => 16 };
        if (independent || bits.ReadBit())
        {
            bits.Skip(idBits);
        }

        for (int i = 1; i < groups; i++)
        {
            if (bits.ReadBit())
            {
                bits.Skip(idBits);
            }
        }

        return null;
    }
}
