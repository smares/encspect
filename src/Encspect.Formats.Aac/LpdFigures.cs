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
    private int _lpc0;
    private int _lpc1;
    private int _lpc2;
    private int _lpc3;
    private int _lpc4;

    public readonly int LpcModeCount => 5;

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

    public void AddLpc(int category)
    {
        switch (category)
        {
            case 0: _lpc0++; break;
            case 1: _lpc1++; break;
            case 2: _lpc2++; break;
            case 3: _lpc3++; break;
            default: _lpc4++; break;
        }
    }

    public readonly int Lpc(int category) => category switch { 0 => _lpc0, 1 => _lpc1, 2 => _lpc2, 3 => _lpc3, _ => _lpc4 };
}

// The lags of one LPD channel stream's ACELP subframes, in quarters of a sample: four ACELP frames of at most four subframes.
[System.Runtime.CompilerServices.InlineArray(Length)]
internal struct LagBuffer
{
    public const int Length = 16;
    private int _first;
}
