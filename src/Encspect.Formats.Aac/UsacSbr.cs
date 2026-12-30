using System.Globalization;
using Encspect.Core;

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

    // The highest pitch in bins that a harmonic frame of the payload states, or -1 where it has none.
    public const int FigureUsacPitch = 8;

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

    private static readonly int[] UsacPointerBits = [1, 2, 2, 3, 3, 3, 3];

    // The time slots of an SBR frame and the slots of the frame before that an envelope may start in (SBR_TIME_SLOTS and SBR_OV_SLOTS of libxaac).
    private const int TimeSlots = 16;
    private const int OverlapSlots = 3;

    public static string? ReadUsac(ref AacBits bits, SbrHeader header, bool pair, bool harmonic, bool interTes, bool independent, scoped Span<int> figures, Span<int> record)
    {
        SbrBands bands = header.Bands!.Value;
        Span<UsacGridState> grids = stackalloc UsacGridState[2];

        record[SbrRecord.Pair] = pair ? 1 : 0;
        record[SbrRecord.Valid] = 0;
        record[SbrRecord.HasPs] = 0;
        record[SbrRecord.Coupling] = 0;
        record[SbrRecord.AmpRes] = header.AmpRes;
        record[SbrRecord.StartFrequency] = header.StartFrequency;
        record[SbrRecord.StopFrequency] = header.StopFrequency;
        record[SbrRecord.XoverBand] = header.XoverBand;
        record[SbrRecord.FrequencyScale] = header.FrequencyScale;
        record[SbrRecord.AlterScale] = header.AlterScale;
        record[SbrRecord.NoiseBands] = header.NoiseBands;
        record[SbrRecord.LimiterBands] = header.LimiterBands;
        record[SbrRecord.LimiterGains] = header.LimiterGains;
        record[SbrRecord.InterpolatedFrequency] = header.InterpolatedFrequency;
        record[SbrRecord.SmoothingMode] = header.SmoothingMode;
        record[SbrRecord.PvcMode] = header.PvcMode;
        record[SbrRecord.Preprocessing] = header.Preprocessing ? 1 : 0;
        record[SbrRecord.IsUsac] = 1;
        Span<int> first = Channel(record, 0);
        Span<int> second = Channel(record, 1);
        int interTesCount = 0;
        int harmonicMode = -1;
        string? error;
        figures[FigureUsacPvc] = 0;
        figures[FigureFrameClass + 2] = -1;
        figures[FigureEnvelopes + 2] = -1;
        first[SbrRecord.IsPvc] = 0;
        second[SbrRecord.IsPvc] = 0;
        if (!pair && header.PvcMode != 0)
        {
            figures[FigureUsacPvc] = 1;
            first[SbrRecord.IsPvc] = 1;
            first[SbrRecord.PatchingMode] = 1;
            first[SbrRecord.Oversampling] = 0;
            first[SbrRecord.PitchInBins] = 0;
            if (harmonic)
            {
                harmonicMode = PatchingFields(ref bits, first);
            }

            int position = (int)bits.Read(4);
            int variable = 0;
            if (bits.ReadBit())
            {
                variable = (int)bits.Read(2) + 1;
                if (variable > 3)
                {
                    return "an SBR frame whose bs_var_len is beyond 3";
                }
            }

            first[SbrRecord.VarLength] = variable;
            first[SbrRecord.NoisePosition] = position;
            grids[0].Noises = position == 0 ? 1 : 2;
            grids[0].NoiseTime = ReadDirections(ref bits, independent, 0, grids[0].Noises);
            StoreDirections(first, SbrRecord.NoiseTime, grids[0].NoiseTime, grids[0].Noises);
            for (int b = 0; b < bands.Noise; b++)
            {
                first[SbrRecord.InverseFilterMode + b] = (int)bits.Read(2);
            }

            if ((error = PvcEnvelope(ref bits, header.PvcMode, independent, first)) is not null)
            {
                return error;
            }

            Noise(ref bits, bands, grids[0].Noises, grids[0].NoiseTime, false, first);
            first[SbrRecord.HasHarmonics] = 0;
            first[SbrRecord.SinePosition] = 31;
            if (bits.ReadBit())
            {
                first[SbrRecord.HasHarmonics] = 1;
                for (int b = 0; b < bands.High; b++)
                {
                    first[SbrRecord.Harmonics + b] = bits.ReadBit() ? 1 : 0;
                }

                if (bits.ReadBit())
                {
                    first[SbrRecord.SinePosition] = (int)bits.Read(5);
                }
            }

            first[SbrRecord.FrameClass] = FrameClassPvc;
            first[SbrRecord.EnvelopeCount] = grids[0].Noises;
            first[SbrRecord.NoiseCount] = grids[0].Noises;
            first[SbrRecord.ChannelAmpRes] = header.AmpRes;
            figures[FigureFrameClass] = FrameClassPvc;
            figures[FigureEnvelopes] = grids[0].Noises;
            grids[0].Envelopes = grids[0].Noises;
        }
        else if (!pair)
        {
            first[SbrRecord.PatchingMode] = 1;
            first[SbrRecord.Oversampling] = 0;
            first[SbrRecord.PitchInBins] = 0;
            if (harmonic)
            {
                harmonicMode = PatchingFields(ref bits, first);
            }

            if ((error = UsacGrid(ref bits, ref grids[0], header.AmpRes, first)) is not null)
            {
                return error;
            }
            grids[0].EnvelopeTime = ReadDirections(ref bits, independent, 0, grids[0].Envelopes);
            grids[0].NoiseTime = ReadDirections(ref bits, independent, 0, grids[0].Noises);
            StoreDirections(first, SbrRecord.EnvelopeTime, grids[0].EnvelopeTime, grids[0].Envelopes);
            StoreDirections(first, SbrRecord.NoiseTime, grids[0].NoiseTime, grids[0].Noises);
            for (int b = 0; b < bands.Noise; b++)
            {
                first[SbrRecord.InverseFilterMode + b] = (int)bits.Read(2);
            }

            UsacEnvelope(ref bits, bands, false, grids[0], interTes, ref interTesCount, first);
            Noise(ref bits, bands, grids[0].Noises, grids[0].NoiseTime, false, first);
            Harmonics(ref bits, bands, first);
            figures[FigureFrameClass] = grids[0].FrameClass;
            figures[FigureEnvelopes] = grids[0].Envelopes;
        }
        else
        {
            bool coupled = bits.ReadBit();
            record[SbrRecord.Coupling] = coupled ? 1 : 0;
            first[SbrRecord.PatchingMode] = second[SbrRecord.PatchingMode] = 1;
            first[SbrRecord.Oversampling] = second[SbrRecord.Oversampling] = 0;
            first[SbrRecord.PitchInBins] = second[SbrRecord.PitchInBins] = 0;
            if (harmonic)
            {
                harmonicMode = PatchingFields(ref bits, first);
                if (coupled)
                {
                    second[SbrRecord.PatchingMode] = first[SbrRecord.PatchingMode];
                    second[SbrRecord.Oversampling] = first[SbrRecord.Oversampling];
                    second[SbrRecord.PitchInBins] = first[SbrRecord.PitchInBins];
                }
                else
                {
                    PatchingFields(ref bits, second);
                }
            }

            if ((error = UsacGrid(ref bits, ref grids[0], header.AmpRes, first)) is not null)
            {
                return error;
            }

            if (coupled)
            {
                grids[1] = grids[0];
                first[..SbrRecord.Envelope].CopyTo(second);
            }
            else if ((error = UsacGrid(ref bits, ref grids[1], header.AmpRes, second)) is not null)
            {
                return error;
            }

            for (int c = 0; c < 2; c++)
            {
                Span<int> channel = c == 0 ? first : second;
                grids[c].EnvelopeTime = ReadDirections(ref bits, independent, 0, grids[c].Envelopes);
                grids[c].NoiseTime = ReadDirections(ref bits, independent, 0, grids[c].Noises);
                StoreDirections(channel, SbrRecord.EnvelopeTime, grids[c].EnvelopeTime, grids[c].Envelopes);
                StoreDirections(channel, SbrRecord.NoiseTime, grids[c].NoiseTime, grids[c].Noises);
            }

            for (int b = 0; b < bands.Noise; b++)
            {
                first[SbrRecord.InverseFilterMode + b] = (int)bits.Read(2);
            }

            if (coupled)
            {
                first.Slice(SbrRecord.InverseFilterMode, 5).CopyTo(second.Slice(SbrRecord.InverseFilterMode, 5));
            }
            else
            {
                for (int b = 0; b < bands.Noise; b++)
                {
                    second[SbrRecord.InverseFilterMode + b] = (int)bits.Read(2);
                }
            }

            if (coupled)
            {
                UsacEnvelope(ref bits, bands, false, grids[0], interTes, ref interTesCount, first);
                Noise(ref bits, bands, grids[0].Noises, grids[0].NoiseTime, false, first);
                UsacEnvelope(ref bits, bands, true, grids[1], interTes, ref interTesCount, second);
                Noise(ref bits, bands, grids[1].Noises, grids[1].NoiseTime, true, second);
            }
            else
            {
                UsacEnvelope(ref bits, bands, false, grids[0], interTes, ref interTesCount, first);
                UsacEnvelope(ref bits, bands, false, grids[1], interTes, ref interTesCount, second);
                Noise(ref bits, bands, grids[0].Noises, grids[0].NoiseTime, false, first);
                Noise(ref bits, bands, grids[1].Noises, grids[1].NoiseTime, false, second);
            }

            Harmonics(ref bits, bands, first);
            Harmonics(ref bits, bands, second);
            figures[FigureFrameClass] = grids[0].FrameClass;
            figures[FigureEnvelopes] = grids[0].Envelopes;
            figures[FigureFrameClass + 2] = grids[1].FrameClass;
            figures[FigureEnvelopes + 2] = grids[1].Envelopes;
        }

        figures[FigureUsacInterTes] = interTesCount;
        figures[FigureUsacEnvelopes] = grids[0].Envelopes + (pair ? grids[1].Envelopes : 0);
        figures[FigureUsacHarmonic] = harmonicMode;
        int pitch = -1;
        for (int c = 0; c < (pair ? 2 : 1); c++)
        {
            Span<int> channel = Channel(record, c);
            if (harmonic && channel[SbrRecord.PatchingMode] == 0)
            {
                pitch = Math.Max(pitch, channel[SbrRecord.PitchInBins]);
            }
        }

        figures[FigureUsacPitch] = pitch;
        figures[FigureCoupling] = pair ? record[SbrRecord.Coupling] : -1;
        int timeCoded = 0;
        figures.Slice(FigureInverseFiltering, 4).Clear();
        for (int c = 0; c < (pair ? 2 : 1); c++)
        {
            Span<int> channel = Channel(record, c);
            for (int e = 0; channel[SbrRecord.IsPvc] == 0 && e < grids[c].Envelopes; e++)
            {
                timeCoded += channel[SbrRecord.EnvelopeTime + e];
            }

            // A coupled pair sends its modes once.
            for (int b = 0; b < bands.Noise && (c == 0 || record[SbrRecord.Coupling] == 0); b++)
            {
                figures[FigureInverseFiltering + channel[SbrRecord.InverseFilterMode + b]]++;
            }
        }

        figures[FigureTimeCoded] = timeCoded;
        record[SbrRecord.Valid] = 1;
        return null;
    }

    private static void StoreDirections(Span<int> channel, int at, int directions, int count)
    {
        for (int e = 0; e < count; e++)
        {
            channel[at + e] = (directions >> e) & 1;
        }
    }

    // sbr_grid of USAC (ixheaacd_sbr_time_freq_grid_info): the frame class, the envelope count (up to 8), the borders and the frequency resolution of each envelope. The borders are read and
    // not checked against the frame.
    private static string? UsacGrid(ref AacBits bits, ref UsacGridState grid, int ampRes, Span<int> channel)
    {
        grid.AmpRes = ampRes;
        grid.FrameClass = (int)bits.Read(2);
        int count;
        Span<int> borders = stackalloc int[10];
        Span<int> rel = stackalloc int[8];
        int noise1 = 0;
        int noiseStart = 0;
        int noiseEnd = 0;
        int transientEnvelope = -1;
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
                    int variable = (int)bits.Read(2);
                    int relative = (int)bits.Read(2);
                    count = relative + 1;
                    for (int k = 0; k < relative; k++)
                    {
                        rel[k] = (int)bits.Read(2);
                    }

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

                    // FIXVAR counts the transient from the last envelope, VARFIX from the first (ixheaacd_sbr_time_freq_grid_info).
                    int transient = grid.FrameClass == 1 ? (pointer == 0 ? -1 : count + 1 - pointer) : (pointer <= 1 ? -1 : pointer - 1);
                    if (grid.FrameClass == 1)
                    {
                        borders[0] = 0;
                        int border = variable + TimeSlots;
                        borders[count] = border;
                        for (int k = relative; k > 0; k--)
                        {
                            border = Math.Max(0, border - ((rel[relative - k] << 1) + 2));
                            borders[k] = border;
                        }

                        noise1 = pointer is 0 or 1 ? borders[relative] : borders[Math.Max(transient, 0)];
                    }
                    else
                    {
                        int border = variable;
                        borders[0] = border;
                        for (int k = 1; k <= relative; k++)
                        {
                            border = Math.Min(TimeSlots, border + ((rel[k - 1] << 1) + 2));
                            borders[k] = border;
                        }

                        borders[count] = TimeSlots;
                        noise1 = pointer == 0 ? borders[1] : pointer == 1 ? borders[relative] : borders[Math.Max(transient, 0)];
                    }

                    noiseStart = borders[0];
                    noiseEnd = borders[count];
                    transientEnvelope = transient;
                    break;
                }

            default:
                {
                    int lead = (int)bits.Read(2);
                    int trail = (int)bits.Read(2);
                    int trailBorders = (int)bits.Read(2);
                    int leadBorders = (int)bits.Read(2);
                    count = leadBorders + trailBorders + 1;
                    for (int k = 0; k < trailBorders + leadBorders; k++)
                    {
                        rel[k] = (int)bits.Read(2);
                    }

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

                    int border = lead;
                    borders[0] = border;
                    for (int k = 1; k <= trailBorders; k++)
                    {
                        border += (rel[k - 1] << 1) + 2;
                        borders[k] = border;
                    }

                    border = trail + TimeSlots;
                    borders[count] = border;
                    for (int k = 0, i = count; k < leadBorders; k++)
                    {
                        border -= (rel[trailBorders + k] << 1) + 2;
                        borders[--i] = border;
                    }

                    int transient = pointer == 0 ? -1 : count + 1 - pointer;
                    noise1 = count == 1 ? 0 : pointer is 0 or 1 ? borders[count - 1] : borders[Math.Max(transient, 0)];
                    noiseStart = lead;
                    noiseEnd = trail + TimeSlots;
                    transientEnvelope = transient;
                    break;
                }
        }

        grid.Envelopes = count;
        grid.Noises = count > 1 ? 2 : 1;
        if (grid.FrameClass != 0)
        {
            string? problem = ValidateBorders(borders, count, grid.Noises, noiseStart, noise1, noiseEnd, transientEnvelope);
            if (problem is not null)
            {
                return problem;
            }
        }
        else
        {
            // FIXFIX: the envelopes divide the 16 time slots evenly, and the noise floor's middle border is the envelope border at half of them.
            for (int k = 0; k <= count; k++)
            {
                borders[k] = k * 16 / count;
            }

            noiseStart = 0;
            noise1 = count == 1 ? 16 : borders[count / 2];
            noiseEnd = 16;
        }

        channel[SbrRecord.FrameClass] = grid.FrameClass;
        channel[SbrRecord.EnvelopeCount] = count;
        channel[SbrRecord.NoiseCount] = grid.Noises;
        channel[SbrRecord.ChannelAmpRes] = grid.AmpRes;
        channel[SbrRecord.Transient] = transientEnvelope;
        for (int k = 0; k <= count; k++)
        {
            channel[SbrRecord.Borders + k] = borders[k];
        }

        channel[SbrRecord.NoiseBorders] = noiseStart;
        channel[SbrRecord.NoiseBorders + grid.Noises] = noiseEnd;
        if (grid.Noises == 2)
        {
            channel[SbrRecord.NoiseBorders + 1] = noise1;
        }

        for (int k = 0; k < count; k++)
        {
            channel[SbrRecord.FrequencyResolution + k] = (grid.Resolutions >> k) & 1;
        }

        return null;
    }

    // libxaac's ixheaacd_validate_frame_info for a frame of 16 time slots: the borders rise, the first is no later than the overlap and the last lies in 16 to 19, the transient envelope
    // is one of the envelopes, and each border of a noise floor is the border of an envelope.
    private static string? ValidateBorders(ReadOnlySpan<int> borders, int count, int noises, int noiseStart, int noise1, int noiseEnd, int transient)
    {
        if (count < 1 || count > 8 || transient > count)
        {
            return "envelope borders that are not valid";
        }

        int start = borders[0];
        int end = borders[count];
        if (start < 0 || start >= end || start > OverlapSlots || end < TimeSlots || end > TimeSlots + OverlapSlots)
        {
            return string.Create(CultureInfo.InvariantCulture, $"envelope borders from {start} to {end}, outside what a frame of {TimeSlots} time slots allows");
        }

        for (int i = 0; i < count; i++)
        {
            if (borders[i] > borders[i + 1])
            {
                return "envelope borders that do not rise";
            }
        }

        if (noiseStart != start || noiseEnd != end)
        {
            return "noise floor borders that differ from the envelopes'";
        }

        if (noises == 2)
        {
            bool found = false;
            for (int j = 0; j < count; j++)
            {
                found |= borders[j] == noise1;
            }

            if (!found)
            {
                return "a noise floor border that is no envelope border";
            }
        }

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

    // sbr_envelope with USAC's inter-TES flag after each envelope's data: bs_temp_shape and, if set, bs_inter_temp_shape_mode of 2 bits. The record stores 0 for an envelope without the tool
    // and the mode plus 1 for one with it.
    private static void UsacEnvelope(ref AacBits bits, SbrBands bands, bool balance, in UsacGridState grid, bool interTes, ref int interTesCount, Span<int> channel)
    {
        bool coarse = grid.AmpRes != 0;
        int startBits = balance ? (coarse ? 5 : 6) : (coarse ? 6 : 7);
        Huffman time = balance ? (coarse ? Codebooks.SbrBalance30Time : Codebooks.SbrBalance15Time) : (coarse ? Codebooks.SbrEnvelope30Time : Codebooks.SbrEnvelope15Time);
        Huffman frequency = balance ? (coarse ? Codebooks.SbrBalance30Frequency : Codebooks.SbrBalance15Frequency)
            : (coarse ? Codebooks.SbrEnvelope30Frequency : Codebooks.SbrEnvelope15Frequency);
        for (int e = 0; e < grid.Envelopes; e++)
        {
            int count = ((grid.Resolutions >> e) & 1) != 0 ? bands.High : bands.Low;
            Span<int> values = channel.Slice(SbrRecord.Envelope + (e * SbrRecord.EnvelopeStride), SbrRecord.EnvelopeStride);
            if (((grid.EnvelopeTime >> e) & 1) == 0)
            {
                values[0] = (int)bits.Read(startBits);
                for (int band = 1; band < count; band++)
                {
                    values[band] = frequency.Decode(ref bits) - frequency.Offset;
                }
            }
            else
            {
                for (int band = 0; band < count; band++)
                {
                    values[band] = time.Decode(ref bits) - time.Offset;
                }
            }

            channel[SbrRecord.InterTes + e] = 0;
            if (interTes && bits.ReadBit())
            {
                channel[SbrRecord.InterTes + e] = (int)bits.Read(2) + 1;
                interTesCount++;
            }
        }
    }

    private static void Noise(ref AacBits bits, SbrBands bands, int noises, int directions, bool balance, Span<int> channel)
    {
        Huffman time = balance ? Codebooks.SbrNoiseBalanceTime : Codebooks.SbrNoiseTime;
        Huffman frequency = balance ? Codebooks.SbrBalance30Frequency : Codebooks.SbrEnvelope30Frequency;
        for (int n = 0; n < noises; n++)
        {
            Span<int> values = channel.Slice(SbrRecord.Noise + (n * SbrRecord.NoiseStride), SbrRecord.NoiseStride);
            if (((directions >> n) & 1) == 0)
            {
                values[0] = (int)bits.Read(5);
                for (int band = 1; band < bands.Noise; band++)
                {
                    values[band] = frequency.Decode(ref bits) - frequency.Offset;
                }
            }
            else
            {
                for (int band = 0; band < bands.Noise; band++)
                {
                    values[band] = time.Decode(ref bits) - time.Offset;
                }
            }
        }
    }

    // bs_add_harmonic_flag and its flag for each high resolution band.
    private static void Harmonics(ref AacBits bits, SbrBands bands, Span<int> channel)
    {
        bool present = bits.ReadBit();
        channel[SbrRecord.HasHarmonics] = present ? 1 : 0;
        if (!present)
        {
            return;
        }

        for (int band = 0; band < bands.High; band++)
        {
            channel[SbrRecord.Harmonics + band] = bits.ReadBit() ? 1 : 0;
        }
    }

    // sbr_patching_mode and, for the harmonic transposer (mode 0), the oversampling and pitch-in-bins fields; returns the mode.
    private static int PatchingFields(ref AacBits bits, Span<int> channel)
    {
        int mode = (int)bits.Read(1);
        channel[SbrRecord.PatchingMode] = mode;
        channel[SbrRecord.Oversampling] = 0;
        channel[SbrRecord.PitchInBins] = 0;
        if (mode == 0)
        {
            channel[SbrRecord.Oversampling] = (int)bits.Read(1);
            if (bits.ReadBit())
            {
                channel[SbrRecord.PitchInBins] = (int)bits.Read(7);
            }
        }

        return mode;
    }

    // pvc_envelope (ixheaacd_read_esbr_pvc_envelope): the division mode, the noise mode and the prediction filter ids, which a mode of up to 3 gives by run lengths and the others by a
    // flag per fixed-length group of time slots. The ids stay as coded: -1 stands for the id of the frame before (the decoder knows it).
    private static string? PvcEnvelope(ref AacBits bits, int pvcMode, bool independent, Span<int> channel)
    {
        // libxaac reads into 17 ids (PVC_NUM_TIME_SLOTS + 1) and uses the first 16, so a run that ends exactly at the 16th slot is valid.
        Span<int> read = stackalloc int[17];
        read.Clear();
        string? error = PvcEnvelope(ref bits, pvcMode, independent, channel, read);
        read[..16].CopyTo(channel.Slice(SbrRecord.PvcIds, 16));
        return error;
    }

    private static string? PvcEnvelope(ref AacBits bits, int pvcMode, bool independent, Span<int> channel, scoped Span<int> ids)
    {
        int divisionMode = (int)bits.Read(3);
        int noiseMode = (int)bits.Read(1);
        channel[SbrRecord.PvcDivision] = divisionMode;
        channel[SbrRecord.PvcNoiseMode] = noiseMode;
        int idBits = pvcMode == 3 ? 0 : 7;
        if (divisionMode <= 3)
        {
            ids[0] = !independent && bits.ReadBit() ? -1 : (int)bits.Read(idBits);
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

                for (int j = 1; j < length; j++, k++)
                {
                    ids[k] = ids[k - 1];
                }

                ids[k++] = (int)bits.Read(idBits);
            }

            for (; k < 16; k++)
            {
                ids[k] = ids[k - 1];
            }

            return null;
        }

        int groups = divisionMode switch { 4 => 2, 5 => 4, 6 => 8, _ => 16 };
        int fixedLength = 16 / groups;
        ids[0] = independent || bits.ReadBit() ? (int)bits.Read(idBits) : -1;
        int at = 1;
        for (int j = 1; j < fixedLength; j++, at++)
        {
            ids[at] = ids[at - 1];
        }

        for (int i = 1; i < groups; i++)
        {
            if (bits.ReadBit())
            {
                ids[at++] = (int)bits.Read(idBits);
            }
            else
            {
                ids[at] = ids[at - 1];
                at++;
            }

            for (int j = 1; j < fixedLength; j++, at++)
            {
                ids[at] = ids[at - 1];
            }
        }

        return null;
    }
}
