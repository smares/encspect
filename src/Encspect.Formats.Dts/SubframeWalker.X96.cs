using System.Runtime.CompilerServices;
using Encspect.Core;

namespace Encspect.Formats.Dts;

// The entropy pass over the subframes of X96 in a core frame (6.2.4.5, 6.2.4.6, Tables 6-9 and 6-10). The subframes and subsubframes are the core's, which has to be walked first.
internal sealed partial class SubframeWalker
{
    private static readonly HuffmanBook[] X96Books17 = [.. "ABCDEFG".Select(c => HuffmanBook.Get(c + "17"))];
    private static readonly HuffmanBook[] X96Books33 = [.. "ABCDEFG".Select(c => HuffmanBook.Get(c + "33"))];

    private readonly int[][] _x96Abits = NewRows(CoreAudioHeader.MaxCoreChannels, X96Header.Subbands);
    private readonly int[][] _x96Pmode = NewRows(CoreAudioHeader.MaxCoreChannels, X96Header.Subbands);
    private readonly int[][] _x96Pvq = NewRows(CoreAudioHeader.MaxCoreChannels, X96Header.Subbands);
    private readonly int[][] _x96Scale = NewRows(CoreAudioHeader.MaxCoreChannels, X96Header.Subbands);
    private readonly int[][] _x96Join = NewRows(CoreAudioHeader.MaxCoreChannels, X96Header.Subbands);
    private readonly int[] _x96JoinShuff = new int[CoreAudioHeader.MaxCoreChannels];

    // lent holds the planes of a session that decodes 96 kHz, or is empty; a is the core's audio header.
    public SubframeWalk WalkX96(byte[] data, int startBit, int endBit, CoreAudioHeader a, X96Header x, SampleBuffers lent, CancellationToken cancellation)
    {
        var walk = new SubframeWalk();
        _data = data;
        _pos = startBit;
        _limit = endBit;
        _isOverrun = false;
        if (x.EndSubband.Length != a.Channels)
        {
            Fail(walk, WalkProblem.Invalid, $"{x.EndSubband.Length} channels", 0);
            return walk;
        }

        for (int sf = 0; sf < a.Subframes; sf++)
        {
            cancellation.ThrowIfCancellationRequested();
            int start = _pos;
            if (!X96Subframe(walk, a, x, sf, lent) || walk.Problem != WalkProblem.None)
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
        if (!lent.IsEmpty)
        {
            StoreX96Header(lent, a, x, Seed(data, startBit / 8, endBit / 8));
        }

        return walk;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private bool X96Subframe(SubframeWalk walk, CoreAudioHeader a, X96Header x, int sf, SampleBuffers lent)
    {
        int channels = a.Channels;
        int first = x.FirstSubband;
        int ssc = _ssc[sf];
        for (int ch = 0; ch < channels; ch++)
        {
            Array.Clear(_x96Pmode[ch]);
            Array.Clear(_x96Pvq[ch]);
            for (int n = first; n < x.EndSubband[ch]; n++)
            {
                _x96Pmode[ch][n] = (int)Read(1);
            }
        }

        for (int ch = 0; ch < channels; ch++)
        {
            for (int n = first; n < x.EndSubband[ch]; n++)
            {
                if (_x96Pmode[ch][n] != 0)
                {
                    _x96Pvq[ch][n] = (int)Read(12);
                }
            }
        }

        // ABITS96 are coded as differences (6.2.4.5).
        int limit = x.IsHighResolution ? 15 : 7;
        for (int ch = 0; ch < channels; ch++)
        {
            Array.Clear(_x96Abits[ch]);
            int select = x.Bhuff[ch];
            int sum = 0;
            for (int n = first; n < x.EndSubband[ch]; n++)
            {
                sum = select < 7 ? sum + Symbol((x.IsHighResolution ? X96Books33 : X96Books17)[select]) : (int)Read(x.IsHighResolution ? 4 : 3);
                if (sum < 0 || sum > limit)
                {
                    Fail(walk, WalkProblem.Invalid, $"ABITS96 {sum} is outside 0 to {limit} (6.2.4.5)", sf);
                    return false;
                }

                _x96Abits[ch][n] = sum;
            }
        }

        for (int ch = 0; ch < channels; ch++)
        {
            Array.Clear(_x96Scale[ch]);
            int select = x.Shuff[ch];
            if (select > 5)
            {
                Fail(walk, WalkProblem.Invalid, $"SHUFF96 {select} is invalid (Table 6-6)", sf);
                return false;
            }

            int sum = 0;
            for (int n = first; n < x.EndSubband[ch]; n++)
            {
                if (!ScaleFactor(walk, select, ref sum, out _x96Scale[ch][n], sf))
                {
                    return false;
                }
            }
        }

        for (int ch = 0; ch < channels; ch++)
        {
            Array.Clear(_x96Join[ch]);
            _x96JoinShuff[ch] = x.Joinx[ch] > 0 ? (int)Read(3) : 0;
        }

        for (int ch = 0; ch < channels; ch++)
        {
            int source = x.Joinx[ch] - 1;
            if (source < 0 || source >= channels)
            {
                continue;
            }

            int select = _x96JoinShuff[ch];
            if (select > 6)
            {
                Fail(walk, WalkProblem.Invalid, "JOIN_SHUFF96 7 is invalid", sf);
                return false;
            }

            for (int n = x.EndSubband[ch]; n < x.EndSubband[source]; n++)
            {
                int index = select switch
                {
                    5 => (int)Read(6),
                    6 => (int)Read(7),
                    _ => Symbol(ScaleBooks[select]),
                };
                index += 64;
                if (index is < 0 or > 128)
                {
                    Fail(walk, WalkProblem.Invalid, $"the joint scale factor index {index} is outside the table (D.3)", sf);
                    return false;
                }

                // Stored as 1 + the index, 0 saying that the subband is not copied.
                _x96Join[ch][n] = 1 + index;
            }
        }

        if (a.HasCrc)
        {
            Read(16);
        }

        CountX96(walk, x, channels);
        if (!lent.IsEmpty)
        {
            StoreX96Side(lent, a, x, sf);
        }

        // The vector quantized subbands: 10 bits for each 16 samples (6.2.4.6).
        int vectors = (ssc + 1) / 2;
        for (int ch = 0; ch < channels; ch++)
        {
            for (int n = first; n < x.EndSubband[ch]; n++)
            {
                if (_x96Abits[ch][n] != 1)
                {
                    continue;
                }

                for (int m = 0; m < vectors; m++)
                {
                    int index = (int)Read(10);
                    if (!lent.IsEmpty)
                    {
                        lent.Channel(ch)[LentLayout.X96SamplesAt(a.Subframes, sf, n) + m] = index;
                    }
                }
            }
        }

        if (_isOverrun)
        {
            return false;
        }

        for (int sub = 0; sub < ssc; sub++)
        {
            for (int ch = 0; ch < channels; ch++)
            {
                for (int n = first; n < x.EndSubband[ch]; n++)
                {
                    // ABITS96 above 1 is the core's quantizer of one number less.
                    int abits = _x96Abits[ch][n] - 1;
                    if (abits <= 0)
                    {
                        continue;
                    }

                    if (!Samples(walk, x.Sel[ch], abits, sf))
                    {
                        return false;
                    }

                    if (!lent.IsEmpty)
                    {
                        _samples.CopyTo(lent.Channel(ch)[(LentLayout.X96SamplesAt(a.Subframes, sf, n) + (sub * 8))..]);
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

        walk.Samples += ssc * 8;
        return !_isOverrun;
    }

    private void CountX96(SubframeWalk walk, X96Header x, int channels)
    {
        for (int ch = 0; ch < channels; ch++)
        {
            int source = x.Joinx[ch] - 1;
            if (source >= 0 && source < channels && x.EndSubband[source] > x.EndSubband[ch])
            {
                walk.Subbands = Math.Max(walk.Subbands, x.EndSubband[source]);
            }

            for (int n = x.FirstSubband; n < x.EndSubband[ch]; n++)
            {
                bool isNoise = _x96Abits[ch][n] == 0;
                if (isNoise && _x96Scale[ch][n] == 0)
                {
                    continue;
                }

                walk.Subbands = Math.Max(walk.Subbands, n + 1);
                walk.ActiveSubbands++;
                walk.NoiseSubbands += isNoise ? 1 : 0;
            }
        }
    }

    private void StoreX96Side(SampleBuffers lent, CoreAudioHeader a, X96Header x, int sf)
    {
        for (int ch = 0; ch < a.Channels; ch++)
        {
            Span<int> plane = lent.Channel(ch);
            for (int n = 0; n < X96Header.Subbands; n++)
            {
                int meta = LentLayout.X96MetaAt(a.Subframes, sf, n);
                plane[meta] = n >= x.FirstSubband && n < x.EndSubband[ch] ? _x96Abits[ch][n] : -1;
                plane[meta + 1] = _x96Pmode[ch][n];
                plane[meta + 2] = _x96Pvq[ch][n];
                plane[meta + 3] = _x96Scale[ch][n];
                plane[meta + 4] = _x96Join[ch][n];
            }
        }
    }

    // Written once the whole extension has been read: until then the plane says that there is nothing to use.
    private static void StoreX96Header(SampleBuffers lent, CoreAudioHeader a, X96Header x, int seed)
    {
        for (int ch = 0; ch < a.Channels; ch++)
        {
            Span<int> plane = lent.Channel(ch)[LentLayout.X96Start(a.Subframes)..];
            int source = x.Joinx[ch] - 1;
            bool joins = source >= 0 && source < a.Channels;
            plane[0] = 1;
            plane[1] = joins ? source + 1 : 0;
            plane[2] = seed;
        }
    }

    // The seed of the frame's noise, from the extension's own bytes (FNV-1a): a unit's noise depends on nothing before it, and repeats only where the extension's bytes are identical.
    private static int Seed(byte[] data, int start, int end)
    {
        uint hash = 2166136261;
        for (int i = start; i < Math.Min(end, data.Length); i++)
        {
            hash = (hash ^ data[i]) * 16777619;
        }

        return unchecked((int)hash);
    }
}
