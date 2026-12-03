namespace Encspect.Formats.Aac;

// The IPD and OPD indexes of parametric stereo's phase differences (ISO/IEC 14496-3 8.4.2, Table 8.31: index k is the phase k pi / 4) as the decoder adds the coded differences up, modulo 8, across frequency or
// across time (the previous envelope's, or the last of the block before for a block's first envelope), in the bands the IID mode names (nr_ipdopd_par: 5, 11 or 17). A block that carries no phase differences
// restarts the sums from 0, as the decoder does; a block with the extension but no envelopes holds the indexes of the block before. Kept per stream by the block reader, whose blocks arrive in order.
internal sealed class PsPhaseIndices
{
    public const int MaxBands = SbrRecord.PsPhaseStride;

    private readonly int[] _ipdPrevious = new int[34];
    private readonly int[] _opdPrevious = new int[34];
    private readonly int[,] _ipd = new int[SbrRecord.PsMaxEnvelopes, 34];
    private readonly int[,] _opd = new int[SbrRecord.PsMaxEnvelopes, 34];

    // Whether the block last given carries phase differences, and the indexes of its last envelope (the ones the next block starts from), in the first Count entries.
    public bool HasPhases { get; private set; }

    public int Count { get; private set; }

    public byte[] Ipd { get; } = new byte[MaxBands];

    public byte[] Opd { get; } = new byte[MaxBands];

    // A raw data block's ps_data (the record's slice at SbrRecord.Ps).
    public void Add(ReadOnlySpan<int> ps)
    {
        HasPhases = false;
        int envelopes = ps[SbrRecord.PsEnvelopes];
        if (envelopes < 0 || ps[SbrRecord.PsEnableIpdopd] == 0)
        {
            Restart();
            return;
        }

        int iidMode = ps[SbrRecord.PsIidMode];
        int count = iidMode switch { 0 => 5, 1 => 11, _ => 17 };
        int step = iidMode == 0 ? 2 : 1;
        for (int e = 0; e < Math.Min(envelopes, SbrRecord.PsMaxEnvelopes); e++)
        {
            Read(ps, e, count, iidMode, SbrRecord.PsIpdTime, SbrRecord.PsIpd, _ipd, _ipdPrevious);
            Read(ps, e, count, iidMode, SbrRecord.PsOpdTime, SbrRecord.PsOpd, _opd, _opdPrevious);
        }

        int last = Math.Min(envelopes, SbrRecord.PsMaxEnvelopes) - 1;
        if (last >= 0)
        {
            for (int i = 0; i < 34; i++)
            {
                _ipdPrevious[i] = _ipd[last, i];
                _opdPrevious[i] = _opd[last, i];
            }
        }

        // A block with the extension and no envelopes holds the indexes of the block before (Table 8.52), which are in the lowest entries of the 20-band form for IID mode 0.
        for (int i = 0; i < count; i++)
        {
            Ipd[i] = (byte)_ipdPrevious[i * step];
            Opd[i] = (byte)_opdPrevious[i * step];
        }

        Count = count;
        HasPhases = true;
    }

    // A raw data block without ps_data, or without phase differences in it: the next block's differences across time start from 0.
    public void Restart()
    {
        HasPhases = false;
        Array.Clear(_ipdPrevious);
        Array.Clear(_opdPrevious);
    }

    private void Read(ReadOnlySpan<int> ps, int e, int count, int iidMode, int timeAt, int dataAt, int[,] table, int[] previous)
    {
        bool time = ps[timeAt + e] != 0;
        int step = iidMode == 0 ? 2 : 1;
        int at = 0;
        for (int i = 0; i < count; i++)
        {
            int raw = ps[dataAt + (e * SbrRecord.PsPhaseStride) + i];
            int basis;
            if (time)
            {
                basis = e == 0 ? previous[at] : table[e - 1, at];
                at += step;
            }
            else
            {
                basis = i == 0 ? 0 : table[e, i - 1];
            }

            table[e, i] = (basis + raw) & 7;
        }

        for (int i = count; i < 34; i++)
        {
            table[e, i] = 0;
        }

        // The 10-band form is held in the 20-band one, each parameter twice.
        if (iidMode == 0)
        {
            for (int i = 19; i > 0; i--)
            {
                table[e, i] = table[e, i >> 1];
            }
        }
    }
}
