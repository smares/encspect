using System.Runtime.CompilerServices;
using Encspect.Core;

namespace Encspect.Formats.Dts;

// The entropy pass over the channel sets of XBR (6.3.7, Tables 6-14 and 6-15): residuals of the subbands of the channels of the core, then of XCh. The subframes and subsubframes
// and the transient modes are the core's, which has to be walked first.
internal sealed partial class SubframeWalker
{
    // No quantizer of XBR has a Huffman code: the block code up to ABITS 7, plain codes above.
    private static readonly int[] NoBooks = [.. Enumerable.Repeat(int.MaxValue, 10)];

    private readonly int[][] _xbrAbits = NewRows(CoreAudioHeader.MaxChannels, 32);
    private readonly int[] _xbrScaleBits = new int[CoreAudioHeader.MaxChannels];
    private readonly int[] _xbrWidths = new int[CoreAudioHeader.MaxChannels];

    // The sets' data (the bytes from the plan's DataStart on), for the channels of a: the core's, and XCh's where its walk was made. lent holds the planes of a session that
    // decodes XBR, or is empty, and planes is the count of channels they have, which XCh's is not among where the session does not decode it. Sets for channels that a does not have are skipped.
    public SubframeWalk WalkXbr(byte[] data, XbrPlan plan, CoreAudioHeader a, SampleBuffers lent, int planes, bool hasX96, CancellationToken cancellation)
    {
        var walk = new SubframeWalk();
        _data = data;
        int first = 0;
        long at = 0;
        for (int set = 0; set < plan.SetSizes.Length; set++)
        {
            int[] bands = plan.ActiveSubbands[set];
            int size = plan.SetSizes[set];
            if (first + bands.Length > a.Channels)
            {
                break;
            }

            _pos = (int)at * 8;
            _limit = (int)Math.Min((at + size) * 8, (long)(data.Length - 8) * 8);
            _isOverrun = _pos > _limit;
            walk.Subframes = 0;
            for (int sf = 0; sf < a.Subframes; sf++)
            {
                cancellation.ThrowIfCancellationRequested();
                int start = _pos;
                if (!XbrSubframe(walk, a, plan, bands, first, sf, lent, planes, hasX96) || walk.Problem != WalkProblem.None)
                {
                    if (walk.Problem == WalkProblem.None)
                    {
                        Fail(walk, WalkProblem.Overrun, "the data ends inside it", sf);
                        walk.ProblemBit = start;
                    }

                    return walk;
                }

                walk.Subframes++;
            }

            walk.EndBit = _pos;
            first += bands.Length;
            at += size;
        }

        return walk;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private bool XbrSubframe(SubframeWalk walk, CoreAudioHeader a, XbrPlan plan, int[] bands, int first, int sf, SampleBuffers lent, int planes, bool hasX96)
    {
        int channels = bands.Length;
        int ssc = _ssc[sf];
        for (int i = 0; i < channels; i++)
        {
            if (bands[i] > 32)
            {
                Fail(walk, WalkProblem.Invalid, $"{bands[i]} active subbands, above the 32 of a stream without X96", sf);
                return false;
            }

            _xbrWidths[i] = (int)Read(2) + 2;
        }

        for (int i = 0; i < channels; i++)
        {
            for (int n = 0; n < bands[i]; n++)
            {
                int abits = (int)Read(_xbrWidths[i]);
                if (abits >= SubframeTables.StepSizeLossless.Length || SubframeTables.StepSizeLossless[abits] < 0)
                {
                    Fail(walk, WalkProblem.Invalid, $"ABITS {abits} has no step size (D.2)", sf);
                    return false;
                }

                _xbrAbits[i][n] = abits;
            }
        }

        for (int i = 0; i < channels; i++)
        {
            _xbrScaleBits[i] = (int)Read(3);
            if (_xbrScaleBits[i] < 1)
            {
                Fail(walk, WalkProblem.Invalid, "a scale factor index width of 0 bits (6.3.7, Table 6-14)", sf);
                return false;
            }
        }

        for (int i = 0; i < channels; i++)
        {
            int channel = first + i;
            ReadOnlySpan<int> table = a.Shuff[channel] == 6 ? SubframeTables.ScaleFactor7 : SubframeTables.ScaleFactor6;
            for (int n = 0; n < bands[i]; n++)
            {
                int abits = _xbrAbits[i][n];
                int transient = plan.UsesTransientModes ? _tmodeHistory[sf][channel][n] : 0;
                int before = 0;
                int after = 0;
                if (abits > 0)
                {
                    if (!XbrScale(walk, table, _xbrScaleBits[i], out before, sf) || (transient > 0 && !XbrScale(walk, table, _xbrScaleBits[i], out after, sf)))
                    {
                        return false;
                    }

                    walk.Subbands = Math.Max(walk.Subbands, n + 1);
                }

                if (!lent.IsEmpty && channel < planes)
                {
                    Span<int> meta = lent.Channel(channel)[LentLayout.XbrMetaAt(a.Subframes, hasX96, sf, n)..];
                    meta[0] = abits;
                    meta[1] = before;
                    meta[2] = after;
                    meta[3] = transient;
                }
            }

            for (int n = bands[i]; n < 32 && !lent.IsEmpty && channel < planes; n++)
            {
                lent.Channel(channel)[LentLayout.XbrMetaAt(a.Subframes, hasX96, sf, n)] = 0;
            }
        }

        if (_isOverrun)
        {
            return false;
        }

        for (int sub = 0; sub < ssc; sub++)
        {
            for (int i = 0; i < channels; i++)
            {
                for (int n = 0; n < bands[i]; n++)
                {
                    int abits = _xbrAbits[i][n];
                    if (abits == 0)
                    {
                        continue;
                    }

                    if (!Samples(walk, NoBooks, abits, sf))
                    {
                        return false;
                    }

                    if (!lent.IsEmpty && first + i < planes)
                    {
                        _samples.CopyTo(lent.Channel(first + i)[(LentLayout.XbrSamplesAt(a.Subframes, hasX96, sf, n) + (sub * 8))..]);
                    }
                }
            }

            if (_isOverrun)
            {
                return false;
            }

            if (sub == ssc - 1 || a.SyncPerSubsubframe)
            {
                int start = _pos;
                if (Read(16) != Dsync)
                {
                    Fail(walk, WalkProblem.Sync, sub == ssc - 1 ? "the subframe does not end with the word 0xFFFF" : $"subsubframe {Counts.Number(sub + 1)} does not end with the word 0xFFFF", sf);
                    walk.ProblemBit = start;
                    return false;
                }
            }
        }

        return !_isOverrun;
    }

    // A scale factor of XBR is the table's value at the index itself (6.3.7.2).
    private bool XbrScale(SubframeWalk walk, ReadOnlySpan<int> table, int bits, out int value, int sf)
    {
        int index = (int)Read(bits);
        value = (uint)index < (uint)table.Length ? table[index] : -1;
        if (value < 0)
        {
            Fail(walk, WalkProblem.Invalid, $"the scale factor index {index} is invalid (D.1)", sf);
            return false;
        }

        return true;
    }
}
