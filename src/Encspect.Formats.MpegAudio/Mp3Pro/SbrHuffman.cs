using Encspect.Core;

namespace Encspect.Formats.MpegAudio.Mp3Pro;

// A codebook of SbrFormatData (ISO/IEC 14496-3, Tables 4.A.79 to 4.A.88) as a binary tree; symbols are offset so that the middle entry is 0.
internal sealed class SbrHuffman
{
    private readonly int[] _next;
    private readonly int[] _symbol;

    private SbrHuffman(ReadOnlySpan<uint> codes, ReadOnlySpan<byte> lengths)
    {
        int offset = (codes.Length - 1) / 2;
        var next = new List<int> { 0, 0 };
        var symbols = new List<int> { int.MinValue, int.MinValue };
        for (int i = 0; i < codes.Length; i++)
        {
            int node = 0;
            for (int b = lengths[i] - 1; b >= 0; b--)
            {
                int bit = (int)((codes[i] >> b) & 1);
                int slot = (node * 2) + bit;
                if (next[slot] == 0)
                {
                    next[slot] = next.Count / 2;
                    next.Add(0);
                    next.Add(0);
                    symbols.Add(int.MinValue);
                    symbols.Add(int.MinValue);
                }

                node = next[slot];
                if (b == 0)
                {
                    symbols[node * 2] = i - offset;
                }
            }
        }

        _next = [.. next];
        _symbol = [.. symbols];
    }

    // The codeword's symbol, or false where the bits run out or leave the tree.
    public bool TryRead(ref SbrBits bits, out int value)
    {
        int node = 0;
        while (true)
        {
            if (bits.Overrun)
            {
                value = 0;
                return false;
            }

            node = _next[(node * 2) + bits.Read(1)];
            if (node == 0)
            {
                value = 0;
                return false;
            }

            if (_symbol[node * 2] != int.MinValue)
            {
                value = _symbol[node * 2];
                return true;
            }
        }
    }

    private static readonly SbrHuffman Env15Time = new(SbrFormatData.THuffmanEnv15Codes, SbrFormatData.THuffmanEnv15Bits);
    private static readonly SbrHuffman Env15Frequency = new(SbrFormatData.FHuffmanEnv15Codes, SbrFormatData.FHuffmanEnv15Bits);
    private static readonly SbrHuffman Balance15Time = new(SbrFormatData.THuffmanEnvBal15Codes, SbrFormatData.THuffmanEnvBal15Bits);
    private static readonly SbrHuffman Balance15Frequency = new(SbrFormatData.FHuffmanEnvBal15Codes, SbrFormatData.FHuffmanEnvBal15Bits);
    private static readonly SbrHuffman Env30Time = new(SbrFormatData.THuffmanEnv30Codes, SbrFormatData.THuffmanEnv30Bits);
    private static readonly SbrHuffman Env30Frequency = new(SbrFormatData.FHuffmanEnv30Codes, SbrFormatData.FHuffmanEnv30Bits);
    private static readonly SbrHuffman Balance30Time = new(SbrFormatData.THuffmanEnvBal30Codes, SbrFormatData.THuffmanEnvBal30Bits);
    private static readonly SbrHuffman Balance30Frequency = new(SbrFormatData.FHuffmanEnvBal30Codes, SbrFormatData.FHuffmanEnvBal30Bits);

    public static readonly SbrHuffman NoiseTime = new(SbrFormatData.THuffmanNoise30Codes, SbrFormatData.THuffmanNoise30Bits);
    public static readonly SbrHuffman NoiseBalanceTime = new(SbrFormatData.THuffmanNoiseBal30Codes, SbrFormatData.THuffmanNoiseBal30Bits);

    // The envelope codebook of an amplitude resolution (1: 3.0 dB, 0: 1.5 dB), for a balance channel or not, across time or frequency.
    public static SbrHuffman Envelope(int amplitude, bool isBalance, bool isTime) => (amplitude == 1, isBalance, isTime) switch
    {
        (true, false, true) => Env30Time,
        (true, false, false) => Env30Frequency,
        (true, true, true) => Balance30Time,
        (true, true, false) => Balance30Frequency,
        (false, false, true) => Env15Time,
        (false, false, false) => Env15Frequency,
        (false, true, true) => Balance15Time,
        (false, true, false) => Balance15Frequency,
    };
}
