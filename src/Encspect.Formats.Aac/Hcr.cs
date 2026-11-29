namespace Encspect.Formats.Aac;

// One codeword of the spectral data as the Huffman codeword reordering sees it (ISO/IEC 14496-3 4.6.16.3): where its first value lies in the order the bitstream codes the values
// in (the order a block's record keeps them in), the line of that value within its window, its window (for the order of the pre-sorting), its codebook and its dimension.
internal readonly record struct HcrWord(int Position, int Line, int Window, byte Book, byte Dimension);

// A spectral codeword read one bit at a time, which the reordering needs: the codeword of a segment that is too short for it goes on in another. It reads the Huffman codeword, then the sign
// bits of the nonzero values of an unsigned codebook, then the escape sequences of codebook 11's values of 16 (4.6.3.3), exactly as BlockReader.SpectralValues does with whole bits.
internal struct SerialCodeword
{
    // Per codebook the binary tree of its codewords: node n has the children 2 * n and 2 * n + 1 (bit 0 and 1); a positive entry is the child node, a negative one the leaf of symbol -entry - 1, 0 no codeword.
    private static readonly int[][] Trie = BuildTrie();

    private int _book;
    private int _phase;
    private int[]? _trie;
    private int _node;
    private int _length;
    private int _signAt;
    private int _escapeAt;
    private int _ones;
    private int _word;
    private int _wordBits;

    public int Dimension { get; private set; }

    public int Value0 { get; private set; }

    public int Value1 { get; private set; }

    public int Value2 { get; private set; }

    public int Value3 { get; private set; }

    // How many values of the codeword are escape-coded.
    public int Escapes { get; private set; }

    public void Begin(int physicalBook)
    {
        _book = physicalBook;
        Dimension = Codebooks.Dimension(physicalBook);
        _phase = 0;
        _node = 1;
        _trie = Trie[physicalBook];
        _length = 0;
        _signAt = 0;
        _escapeAt = 0;
        _ones = 0;
        _word = 0;
        _wordBits = 0;
        Value0 = Value1 = Value2 = Value3 = 0;
        Escapes = 0;
    }

    public int this[int k] => k switch { 0 => Value0, 1 => Value1, 2 => Value2, _ => Value3 };

    // Takes the next bit; true when the codeword is complete. A bit sequence that is no codeword, or an escape of more than 8 leading ones, is an error.
    public bool Push(int bit)
    {
        switch (_phase)
        {
            case 0:
                {
                    int next = _trie![(_node << 1) | bit];
                    _length++;
                    if (next < 0)
                    {
                        Split(-next - 1);
                        return StartSigns();
                    }

                    if (next == 0 || _length >= 20)
                    {
                        throw new BlockError("aac.hcr-invalid-codeword", "holds a spectral codeword that is none of its codebook's", null);
                    }

                    _node = next;
                    return false;
                }

            case 1:
                {
                    int k = NextNonZero();
                    if (bit != 0)
                    {
                        Set(k, -this[k]);
                    }

                    _signAt = k + 1;
                    if (NextNonZero() < 0)
                    {
                        return StartEscapes();
                    }

                    return false;
                }

            case 2:
                if (bit != 0)
                {
                    if (++_ones > 8)
                    {
                        throw new BlockError("aac.escape-too-long", "holds an escape sequence of more than 8 leading ones, for a value above 8191", null);
                    }

                    return false;
                }

                _phase = 3;
                _wordBits = _ones + 4;
                _word = 0;
                return false;
            default:
                {
                    _word = (_word << 1) | bit;
                    if (--_wordBits > 0)
                    {
                        return false;
                    }

                    int k = _escapeAt;
                    int magnitude = (1 << (_ones + 4)) + _word;
                    Set(k, this[k] < 0 ? -magnitude : magnitude);
                    Escapes++;
                    _escapeAt = k + 1;
                    return StartEscapes();
                }
        }
    }

    // Takes bits from the segment [low, high) until the codeword is complete or the segment is empty, forward from low or backward from high; true when complete. The Huffman part of the
    // codeword, which is most of the bits, is walked here with its state in locals.
    public bool Run(byte[] bits, ref int low, ref int high, bool backward, ref int bitsLeft)
    {
        while (low < high)
        {
            if (_phase == 0)
            {
                int[] trie = _trie!;
                int node = _node;
                int length = _length;
                int next = 0;
                while (low < high)
                {
                    int bit = backward ? bits[--high] : bits[low++];
                    bitsLeft--;
                    next = trie[(node << 1) | bit];
                    length++;
                    if (next <= 0)
                    {
                        break;
                    }

                    node = next;
                    if (length >= 20)
                    {
                        throw new BlockError("aac.hcr-invalid-codeword", "holds a spectral codeword that is none of its codebook's", null);
                    }
                }

                _node = node;
                _length = length;
                if (next < 0)
                {
                    Split(-next - 1);
                    if (StartSigns())
                    {
                        return true;
                    }

                    continue;
                }

                if (next == 0)
                {
                    throw new BlockError("aac.hcr-invalid-codeword", "holds a spectral codeword that is none of its codebook's", null);
                }

                continue;
            }

            bitsLeft--;
            if (Push(backward ? bits[--high] : bits[low++]))
            {
                return true;
            }
        }

        return false;
    }

    private bool StartSigns()
    {
        _signAt = 0;
        if (_book is not (1 or 2 or 5 or 6) && NextNonZero() >= 0)
        {
            _phase = 1;
            return false;
        }

        return StartEscapes();
    }

    private bool StartEscapes()
    {
        if (_book == 11)
        {
            for (int k = _escapeAt; k < 2; k++)
            {
                if (Math.Abs(this[k]) == 16)
                {
                    _escapeAt = k;
                    _phase = 2;
                    _ones = 0;
                    return false;
                }
            }
        }

        return true;
    }

    private int NextNonZero()
    {
        for (int k = _signAt; k < Dimension; k++)
        {
            if (this[k] != 0)
            {
                _signAt = k;
                return k;
            }
        }

        return -1;
    }

    private void Set(int k, int value)
    {
        switch (k)
        {
            case 0:
                Value0 = value;
                break;
            case 1:
                Value1 = value;
                break;
            case 2:
                Value2 = value;
                break;
            default:
                Value3 = value;
                break;
        }
    }

    // The values of a codeword's symbol (the index in its codebook's table), before sign bits and escapes, as ISO/IEC 14496-3 4.6.3.3 lays them out.
    private void Split(int symbol)
    {
        switch (_book)
        {
            case <= 2:
                Value0 = (symbol / 27) - 1;
                Value1 = ((symbol / 9) % 3) - 1;
                Value2 = ((symbol / 3) % 3) - 1;
                Value3 = (symbol % 3) - 1;
                break;
            case <= 4:
                Value0 = symbol / 27;
                Value1 = (symbol / 9) % 3;
                Value2 = (symbol / 3) % 3;
                Value3 = symbol % 3;
                break;
            case <= 6:
                Value0 = (symbol / 9) - 4;
                Value1 = (symbol % 9) - 4;
                break;
            case <= 8:
                Value0 = symbol / 8;
                Value1 = symbol % 8;
                break;
            case <= 10:
                Value0 = symbol / 13;
                Value1 = symbol % 13;
                break;
            default:
                Value0 = symbol / 17;
                Value1 = symbol % 17;
                break;
        }
    }

    private static int[][] BuildTrie()
    {
        ushort[][] codes = [[], HuffmanData.Codes1, HuffmanData.Codes2, HuffmanData.Codes3, HuffmanData.Codes4, HuffmanData.Codes5, HuffmanData.Codes6,
            HuffmanData.Codes7, HuffmanData.Codes8, HuffmanData.Codes9, HuffmanData.Codes10, HuffmanData.Codes11];
        byte[][] bits = [[], HuffmanData.Bits1, HuffmanData.Bits2, HuffmanData.Bits3, HuffmanData.Bits4, HuffmanData.Bits5, HuffmanData.Bits6,
            HuffmanData.Bits7, HuffmanData.Bits8, HuffmanData.Bits9, HuffmanData.Bits10, HuffmanData.Bits11];
        var tries = new int[12][];
        for (int book = 1; book <= 11; book++)
        {
            var nodes = new List<int>([0, 0, 0, 0]);
            for (int symbol = 0; symbol < codes[book].Length; symbol++)
            {
                int node = 1;
                for (int i = bits[book][symbol] - 1; i >= 0; i--)
                {
                    int at = (node << 1) | ((codes[book][symbol] >> i) & 1);
                    if (i == 0)
                    {
                        nodes[at] = -(symbol + 1);
                        break;
                    }

                    if (nodes[at] <= 0)
                    {
                        nodes[at] = nodes.Count >> 1;
                        nodes.Add(0);
                        nodes.Add(0);
                    }

                    node = nodes[at];
                }
            }

            tries[book] = [.. nodes];
        }

        return tries;
    }
}

// The decoding of reordered spectral data (4.6.16.3): the codewords in the order of the pre-sorting, the segments the reordered data is divided into, the priority codewords at the start
// of each segment, and the other codewords in sets whose segments are visited by trials, the direction of writing alternating from set to set. This is the inverse of the encoder
// description of 4.6.16.3.3.4; the codewords are found by decoding, since their lengths are not stated.
internal sealed class Hcr
{
    private const int MaxWords = 1024;

    // The work arrays of a decode, kept for the next block of the stream (a reader serves one stream on one thread).
    private readonly long[] _keys = new long[MaxWords];
    private readonly int[] _order = new int[MaxWords];
    private readonly HcrWord[] _sorted = new HcrWord[MaxWords];
    private readonly int[] _low = new int[MaxWords];
    private readonly int[] _high = new int[MaxWords];
    private readonly int[] _pending = new int[MaxWords];
    private readonly bool[] _done = new bool[MaxWords];
    private readonly SerialCodeword[] _codeword = new SerialCodeword[MaxWords];

    // The pre-sorting of the codewords of a block's sections (4.6.16.3.3.1): by the codebook's priority, then by the unit's first line, then by the window, then in the order the unit's
    // two codewords of a two-dimensional codebook come in. words holds them in the order the bitstream codes them and is sorted in place.
    public void Sort(HcrWord[] words, int count, bool isShort)
    {
        int lines = isShort ? 128 : 1024;
        int windows = isShort ? 8 : 1;
        long[] keys = _keys;
        int[] order = _order;
        for (int i = 0; i < count; i++)
        {
            HcrWord w = words[i];
            long unit = ((((long)ErTables.Priority[w.Book] * lines) + (w.Line & ~3)) * windows) + w.Window;
            keys[i] = (unit * 4) + (w.Line & 3);
            order[i] = i;
        }

        Array.Sort(keys, order, 0, count);
        for (int i = 0; i < count; i++)
        {
            _sorted[i] = words[order[i]];
        }

        Array.Copy(_sorted, words, count);
    }

    // Decodes the count sorted codewords from the length bits (one 0 or 1 each) into values, which are put at the codeword's position. Returns the number of escape-coded values;
    // throws a BlockError where the segments do not hold the codewords exactly.
    public long Decode(byte[] bitArray, int length, int longest, ReadOnlySpan<HcrWord> words, Span<int> spectrum, out long nonZero, out int last)
    {
        nonZero = 0;
        last = 0;
        int count = words.Length;
        if (count == 0)
        {
            if (length != 0)
            {
                throw new BlockError("aac.hcr-length-mismatch", "states reordered spectral data of bits that no codeword uses", null);
            }

            return 0;
        }

        int[] low = _low;
        int[] high = _high;
        Array.Clear(_done, 0, count);
        int segments = 0;
        int start = 0;
        for (int i = 0; i < count; i++)
        {
            int width = Math.Min(ErTables.MaxCodewordLength[words[i].Book], longest);
            if (start + width > length)
            {
                break;
            }

            low[segments] = start;
            high[segments] = start + width;
            segments++;
            start += width;
        }

        if (segments == 0)
        {
            throw new BlockError("aac.hcr-no-segment", "states reordered spectral data that holds no segment of its codewords' width", null);
        }

        high[segments - 1] = length;
        int bitsLeft = length;
        bool[] done = _done;
        SerialCodeword[] codeword = _codeword;
        long escapes = 0;

        // The priority codewords: the first codeword of each segment, read forward from the segment's start.
        for (int s = 0; s < segments; s++)
        {
            codeword[s].Begin(ErTables.Physical(words[s].Book));
            done[s] = codeword[s].Run(bitArray, ref low[s], ref high[s], false, ref bitsLeft);

            if (!done[s])
            {
                throw new BlockError("aac.hcr-segment-mismatch", "holds a priority codeword that runs past its segment", null);
            }
        }

        // The other codewords, set by set: the codeword b of a set starts in the segment b and goes on in the next segments, one for each trial.
        for (int set = 1; set * segments < count && bitsLeft > 0; set++)
        {
            bool backward = (set & 1) != 0;
            int first = set * segments;

            // The codewords of the set that are not complete, in the order of their segments; a trial visits only these.
            int pending = Math.Min(segments, count - first);
            for (int b = 0; b < pending; b++)
            {
                _pending[b] = b;
                codeword[first + b].Begin(ErTables.Physical(words[first + b].Book));
            }

            for (int trial = 0; trial < segments && pending > 0 && bitsLeft > 0; trial++)
            {
                int kept = 0;
                for (int p = 0; p < pending; p++)
                {
                    int b = _pending[p];
                    int w = first + b;
                    int s = trial + b;
                    if (s >= segments)
                    {
                        s -= segments;
                    }

                    if (low[s] == high[s])
                    {
                        _pending[kept++] = b;
                        continue;
                    }

                    done[w] = codeword[w].Run(bitArray, ref low[s], ref high[s], backward, ref bitsLeft);

                    if (!done[w])
                    {
                        _pending[kept++] = b;
                    }
                }

                pending = kept;
            }
        }

        for (int i = 0; i < count; i++)
        {
            if (!done[i])
            {
                throw new BlockError("aac.hcr-segment-mismatch", "holds a spectral codeword that its segments do not complete", null);
            }
        }

        for (int s = 0; s < segments; s++)
        {
            if (low[s] != high[s])
            {
                throw new BlockError("aac.hcr-segment-mismatch", "holds a segment of reordered spectral data that its codewords do not fill", null);
            }
        }

        for (int i = 0; i < count; i++)
        {
            HcrWord w = words[i];
            SerialCodeword c = codeword[i];
            for (int k = 0; k < w.Dimension; k++)
            {
                spectrum[w.Position + k] = c[k];
            }

            escapes += c.Escapes;
            for (int k = 0; k < w.Dimension; k++)
            {
                if (c[k] != 0)
                {
                    nonZero++;
                    last = Math.Max(last, w.Line + k + 1);
                }
            }
        }

        return escapes;
    }
}
