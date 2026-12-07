namespace Encspect.Formats.Aac;

// What one LPD channel stream states per frame that the coding graphs count: the TCX frames' global gain and noise factor, the ACELP frames' adaptive codebook lags (in quarters of a
// sample, ISO/IEC 23003-3 7.14.5.1) and how the LPC filters are quantized (the five categories of CodingCategories.LpcQuantizerModes).
internal struct LpdFigures
{
    public int AcelpMode;
    public int TcxFrames;
    public int GainSum;
    public int GainMin;
    public int GainMax;
    public int NoiseSum;
    public int NoiseMin;
    public int NoiseMax;
    public int Subframes;
    public LagBuffer Lags;
    public long LagSum;
    public int LagMin;
    public int LagMax;
    private LpcBuffer _lpc;

    public readonly int LpcModeCount => LpcBuffer.Length;

    public LpdFigures(int acelpMode)
    {
        AcelpMode = acelpMode;
        GainMin = NoiseMin = LagMin = int.MaxValue;
        GainMax = NoiseMax = LagMax = -1;
    }

    public void AddTcx(int noiseFactor, int globalGain)
    {
        TcxFrames++;
        GainSum += globalGain;
        GainMin = Math.Min(GainMin, globalGain);
        GainMax = Math.Max(GainMax, globalGain);
        NoiseSum += noiseFactor;
        NoiseMin = Math.Min(NoiseMin, noiseFactor);
        NoiseMax = Math.Max(NoiseMax, noiseFactor);
    }

    public void AddLag(int quarters)
    {
        if (Subframes < LagBuffer.Length)
        {
            Lags[Subframes] = quarters;
        }

        Subframes++;
        LagSum += quarters;
        LagMin = Math.Min(LagMin, quarters);
        LagMax = Math.Max(LagMax, quarters);
    }

    public void AddLpc(int category) => _lpc[category]++;

    public readonly int Lpc(int category) => _lpc[category];
}

// The lags of one LPD channel stream's ACELP subframes, in quarters of a sample: four ACELP frames of at most four subframes.
[System.Runtime.CompilerServices.InlineArray(Length)]
internal struct LagBuffer
{
    public const int Length = 16;
    private int _first;
}

// The LPC filters of one LPD channel stream by quantizer mode, one slot for each of CodingCategories.LpcQuantizerModes.
[System.Runtime.CompilerServices.InlineArray(Length)]
internal struct LpcBuffer
{
    public const int Length = 5;
    private int _first;
}
