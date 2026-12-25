using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Encspect.Formats.MpegAudio.Surround;

namespace Encspect.Tests.Formats.MpegAudio;

// The format data of MP3 Surround (docs/development.md, "Tables"), held on its own: the fixtures' writer reads the codes out of the same source, so a wrong pair in a
// book would round-trip unseen.
public class Mp3SurroundTablesTests
{
    [Fact]
    public void The_books_are_those_of_the_description()
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (uint[] book in SurroundTables.LevelBooks.Concat(SurroundTables.CoherenceBooks))
        {
            hash.AppendData(BitConverter.GetBytes(book.Length));
            hash.AppendData(MemoryMarshal.AsBytes(book.AsSpan()));
        }

        Assert.Equal("4d3c98937bda969705771165965d476c45b2ee2940aefb105290a0e2167be929", Convert.ToHexStringLower(hash.GetHashAndReset()));
    }

    [Fact]
    public void Every_book_is_a_complete_prefix_code_without_a_pair_twice()
    {
        Assert.Equal(16, SurroundTables.LevelBooks.Length);
        Assert.Equal(16, SurroundTables.CoherenceBooks.Length);
        foreach (uint[] book in SurroundTables.LevelBooks.Concat(SurroundTables.CoherenceBooks))
        {
            (uint Code, int Length)[] codes = [.. book.Select(w => (w & 0xFFFF, (int)(w >> 16) & 0xF))];
            Assert.All(codes, c => Assert.InRange(c.Code, 0u, (1u << c.Length) - 1));

            // The code space: every string of 16 bits begins with exactly one code.
            Assert.Equal(1L << 16, codes.Sum(c => 1L << (16 - c.Length)));
            for (int i = 0; i < codes.Length; i++)
            {
                for (int k = 0; k < codes.Length; k++)
                {
                    Assert.False(i != k && codes[i].Length <= codes[k].Length && codes[k].Code >> (codes[k].Length - codes[i].Length) == codes[i].Code, "a code begins another");
                }
            }

            uint[] pairs = [.. book.Where(w => (w & SurroundTables.Escape) == 0).Select(w => w >> 20)];
            Assert.Equal(pairs.Length, pairs.Distinct().Count());
        }
    }

    [Theory]
    [InlineData(44100)]
    [InlineData(48000)]
    public void The_band_ends_follow_from_the_band_edge_rule(int sampleRate)
    {
        int[] table = (sampleRate == 44100 ? SurroundTables.BandEnds44100 : SurroundTables.BandEnds48000).ToArray();

        static double Frequency(double e) => (Math.Pow(10, e / 21.4) - 1) / 0.00437;

        // Bands two steps of the ERB-rate scale wide from 200 Hz, never narrower than the band before, over the 513 bins of a 1024-point transform.
        double e = 21.4 * Math.Log10(1 + (0.00437 * 200));
        var ends = new List<int>();
        for (int bin = 0, last = 0, width = 0; bin < 513; e += 2, last = bin)
        {
            double edge = Frequency(e);
            do
            {
                bin++;
            }
            while (!(edge <= Math.Floor(bin * (double)sampleRate / 1024) && bin > last && bin - last >= width));

            width = ends.Count == 0 ? (int)((Frequency(2) * 1024 / sampleRate) + 0.5) : bin - last;
            ends.Add(Math.Min(bin, 513));
        }

        Assert.Equal(SurroundSyntax.Bands, ends.Count);
        Assert.Equal(ends, table);
    }
}
