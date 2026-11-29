using Encspect.Formats.Aac;

namespace Encspect.Tests.Formats.Aac;

// The codes of the error resilience tools (ISO/IEC 14496-3 Tables 4.166 to 4.168, 4.151 and 4.170) are prefix codes that the lookups the walk reads them with decode.
public class AacErTablesTests
{
    [Fact]
    public void TheRvlcCodewordsAndTheAsymmetricOnesAreTheCodeTheLookupDecodes()
    {
        // Every RVLC codeword is found with its value, every asymmetric one is flagged, and the 15 codewords and the 8 forbidden ones fill the code tree to length 9 exactly.
        int codewords = 0;
        int forbidden = 0;
        double kraft = 0;
        for (int length = 1; length <= ErTables.MaxRvlcLength; length++)
        {
            for (int code = 0; code < 1 << length; code++)
            {
                int value = ErTables.LookUpRvlc(length, code);
                if (value == ErTables.Forbidden)
                {
                    forbidden++;
                    kraft += Math.Pow(2, -length);
                }
                else if (value != ErTables.NoMatch)
                {
                    codewords++;
                    Assert.InRange(value, -7, 7);
                    kraft += Math.Pow(2, -length);
                }
            }
        }

        Assert.Equal(15, codewords);
        Assert.Equal(8, forbidden);
        Assert.Equal(1.0, kraft, 12);
    }

    [Fact]
    public void TheRvlcCodeIsSymmetricExceptForTheForbiddenWords()
    {
        // 4.6.16.2.1: the codewords read the same from both ends, which is what lets a decoder start at the end of the data.
        for (int length = 1; length <= ErTables.MaxRvlcLength; length++)
        {
            for (int code = 0; code < 1 << length; code++)
            {
                if (ErTables.LookUpRvlc(length, code) is ErTables.NoMatch or ErTables.Forbidden)
                {
                    continue;
                }

                int reversed = 0;
                for (int bit = 0; bit < length; bit++)
                {
                    reversed |= ((code >> bit) & 1) << (length - 1 - bit);
                }

                Assert.Equal(code, reversed);
            }
        }
    }

    [Fact]
    public void TheEscapeCodeIsACompletePrefixCode()
    {
        int found = 0;
        double kraft = 0;
        var seen = new HashSet<int>();
        for (int length = 1; length <= ErTables.MaxEscapeLength; length++)
        {
            // Only the codewords of the table, found by probing every code of a length would take 2^20 lookups for the longest, so the check walks the lengths the table uses.
            if (length is not (2 or 3 or 4 or 5 or 6 or 7 or 8 or 9 or 10 or 11 or 12 or 13 or 14 or 15 or 19 or 20))
            {
                continue;
            }

            for (int code = 0; code < 1 << length; code++)
            {
                int value = ErTables.LookUpEscape(length, code);
                if (value != ErTables.NoMatch)
                {
                    found++;
                    kraft += Math.Pow(2, -length);
                    Assert.True(seen.Add(value));
                }
            }
        }

        Assert.Equal(54, found);
        Assert.Equal(1.0, kraft, 12);
    }

    [Fact]
    public void TheVirtualCodebooksLimitTheValuesOfCodebook11()
    {
        Assert.Equal(8191, ErTables.LargestValue[11]);
        Assert.Equal(15, ErTables.LargestValue[16]);
        Assert.Equal(2047, ErTables.LargestValue[31]);
        for (int book = 17; book <= 31; book++)
        {
            Assert.True(ErTables.LargestValue[book] > ErTables.LargestValue[book - 1]);
            Assert.Equal(11, ErTables.Physical(book));
        }

        // The pre-sorting puts codebook 11 first, then 31 down to 16, then 9 and 10 together and so on down to 1 and 2 (4.6.16.3.3.1).
        Assert.Equal(0, ErTables.Priority[11]);
        Assert.Equal(1, ErTables.Priority[31]);
        Assert.Equal(16, ErTables.Priority[16]);
        Assert.Equal(ErTables.Priority[9], ErTables.Priority[10]);
        Assert.Equal(21, ErTables.Priority[1]);
    }
}
