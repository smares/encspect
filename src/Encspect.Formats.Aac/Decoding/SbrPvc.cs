using System.Runtime.CompilerServices;
using Encspect.Core;

namespace Encspect.Formats.Aac.Decoding;

// Predictive vector coding of eSBR's envelope at the ratios 2:1, 8:3 and 4:1, following libxaac's ixheaacd_pvc_process (ixheaacd_pred_vec_block.c; Apache License 2.0,
// Copyright (C) The Android Open Source Project; the notice is in THIRD-PARTY-NOTICES.md): the energies of three groups of low band QMF bands, in decibels and smoothed over time,
// predict the energies of the groups of the high band from the prediction filter id of each time slot.
internal sealed class SbrPvc
{
    public const int Slots = 16;
    private const int Groups = 3;
    private const float MinimumEnergy = 0.1f;
    private const float MinimumDecibels = -10.0f;
    // Far above any energy a valid stream reaches (a full-scale low band is about 100 dB); keeps the prediction finite on crafted input.
    private const float MaximumDecibels = 150.0f;

    // The decibel energies of the last 15 time slots of the frame before and the 16 of this frame, per low band group.
    private readonly float[] _energy = new float[((2 * Slots) - 1) * Groups];
    private readonly float[] _smooth = new float[Slots * Groups];
    private readonly float[] _predicted = new float[Slots * 8];
    private bool _previousWasPvc;
    private int _previousFirstBand = -1;
    private int _previousId;
    private readonly int _rate;

    // rate: how many QMF slots one time slot of the frame spans (libxaac's pvc_rate: 2, or 4 at the ratio 4:1), which makes the low band groups and the high band groups 8 / rate and 8 / rate (12 / rate) bands wide.
    public SbrPvc(int rate = 2)
    {
        _rate = rate;
    }

    // The prediction filter id of the frame's last time slot, which a frame that reuses the id of the frame before starts with.
    public int PreviousId
    {
        get => _previousId;
        set => _previousId = value;
    }

    // A frame that is not PVC leaves the energies as they are and only notes that it was not.
    public void NotPvc(int firstBand)
    {
        _previousWasPvc = false;
        _previousFirstBand = firstBand;
    }

    public void Reset()
    {
        Array.Clear(_energy);
        _previousWasPvc = false;
        _previousFirstBand = -1;
        _previousId = 0;
    }

    // low is the low band's energy of each of the 16 time slots (the mean of two QMF slots) in 32 bands each; ids the 16 prediction filter ids (-1 for the one of the frame before); firstBand
    // the crossover (the first band of the high band); firstSlot the first time slot the frame predicts. The 16 rows of 64 bands of out take the predicted energy of each high band.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void Process(int mode, bool shortSmoothing, ReadOnlySpan<int> ids, int firstBand, int firstSlot, ReadOnlySpan<float> low, Span<float> output)
    {
        int high = mode == 1 ? 8 : 6;
        int perGroup = (high >= 8 ? 8 : 12) / _rate;
        ReadOnlySpan<float> window = mode == 1
            ? (shortSmoothing ? SbrPvcTableData.Window4 : SbrPvcTableData.Window16)
            : (shortSmoothing ? SbrPvcTableData.Window3 : SbrPvcTableData.Window12);
        int[] boundary = mode == 1 ? SbrPvcTableData.Boundaries1 : SbrPvcTableData.Boundaries2;
        float[] scale = mode == 1 ? SbrPvcTableData.Scale1 : SbrPvcTableData.Scale2;
        sbyte[] first = mode == 1 ? SbrPvcTableData.First1 : SbrPvcTableData.First2;
        sbyte[] second = mode == 1 ? SbrPvcTableData.Second1 : SbrPvcTableData.Second2;

        int previousId = ids[Slots - 1] < 0 ? _previousId : ids[Slots - 1];
        Span<int> resolved = stackalloc int[Slots];
        for (int t = 0; t < Slots; t++)
        {
            resolved[t] = ids[t] < 0 ? _previousId : ids[t];
        }

        _previousId = previousId;

        // The groups of low band bands that sit just under the crossover (the bands of a group: 8 / the rate).
        int band = 8 / _rate;
        for (int t = 0; t < Slots; t++)
        {
            for (int g = 0; g < Groups; g++)
            {
                int start = firstBand - (band * Groups) + (band * g);
                float energy;
                if (start >= 0)
                {
                    energy = 0.0f;
                    for (int b = start; b < start + band; b++)
                    {
                        energy += b < 32 ? low[(t * 32) + b] : 0.0f;
                    }

                    energy /= band;
                }
                else
                {
                    energy = MinimumEnergy;
                }

                _energy[((t + Slots - 1) * Groups) + g] = energy > MinimumEnergy ? Math.Min(10 * (float)DetMath.Log10(energy), MaximumDecibels) : MinimumDecibels;
            }
        }

        // libxaac compares first_bnd_idx * pvc_rate with the frame before's own product; the rate is fixed for a stream, so the bands are compared.
        if (!_previousWasPvc || firstBand != _previousFirstBand)
        {
            for (int t = 0; t < Slots - 1 + firstSlot; t++)
            {
                for (int g = 0; g < Groups; g++)
                {
                    _energy[(t * Groups) + g] = _energy[((Slots - 1 + firstSlot) * Groups) + g];
                }
            }
        }

        // The smoothing runs back over the time slots, the last low band group first, through the rows as libxaac's pointer does.
        for (int t = 0; t < Slots; t++)
        {
            for (int g = 0; g < Groups; g++)
            {
                _smooth[(t * Groups) + g] = 0.0f;
            }

            int at = (((t + Slots - 1) * Groups) + (Groups - 1));
            for (int i = 0; i < window.Length; i++)
            {
                for (int g = Groups - 1; g >= 0; g--)
                {
                    _smooth[(t * Groups) + g] += _energy[at] * window[i];
                    at--;
                }
            }
        }

        for (int t = 0; t < Slots; t++)
        {
            int id = resolved[t];
            int group = id < boundary[0] ? 0 : id < boundary[1] ? 1 : 2;
            for (int h = 0; h < high; h++)
            {
                _predicted[(t * 8) + h] = second[(id * high) + h] * scale[Groups];
            }

            for (int b = 0; b < Groups; b++)
            {
                for (int h = 0; h < high; h++)
                {
                    float term = first[(((group * Groups) + b) * high) + h] * scale[b];
                    _predicted[(t * 8) + h] += term * _smooth[(t * Groups) + b];
                }
            }
        }

        for (int t = 0; t < Slots; t++)
        {
            int start = firstBand;
            int end = start + perGroup - 1;
            for (int h = 0; h < high; h++)
            {
                float value = (float)DetMath.Pow(10.0, Math.Clamp(_predicted[(t * 8) + h], -MaximumDecibels, MaximumDecibels) / 10.0);
                for (int b = start; b <= end && b < 64; b++)
                {
                    output[(t * 64) + b] = value;
                }

                start += perGroup;
                if (h >= high - 2)
                {
                    end = 63;
                }
                else
                {
                    end = Math.Min(start + perGroup - 1, 63);
                }
            }
        }

        // The last 15 time slots of the energies are the history of the next frame.
        Array.Copy(_energy, Slots * Groups, _energy, 0, (Slots - 1) * Groups);
        _previousWasPvc = true;
        _previousFirstBand = firstBand;
    }
}
