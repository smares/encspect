using Encspect.Formats.Aac;
using Encspect.Formats.Aac.Decoding;
using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Aac;

// eSBR of the USAC decoder at the ratio 2:1 with copy-up patching. exhale-sbr.m4a and xaac-random-access.m4a use nothing else and decode whole; xaac-esbr-2-1.m4a starts with a frame of the
// harmonic transposer, which the decoder does not decode yet: those units are withheld as a mode transition and the units after them depend on SBR state they lost until an independent unit.
public class UsacEsbrTests
{
    private static Report Analyze(string name)
    {
        using FileStream file = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, "aac", name));
        return Analyzer.CreateDefault().Analyze(name, file, new AnalysisOptions { Decoding = new DecodeOptions { MaxWork = long.MaxValue, Output = _ => new Encspect.Tests.Decoding.DecoderWorkTests.NullSink(), Measure = new MeasureOptions() } });
    }

    [Theory]
    [InlineData("exhale-sbr.m4a")]
    [InlineData("xaac-random-access.m4a")]
    [InlineData("xaac-esbr-copy-up.m4a")]
    [InlineData("xaac-esbr-copy-up-mono.m4a")]
    [InlineData("xaac-esbr-tools.m4a")]
    [InlineData("xaac-esbr-tools-mono.m4a")]
    public void AStreamOfCopyUpPatchingDecodesWhole(string name)
    {
        Report report = Analyze(name);

        StreamInfo stream = report.Streams.Single();
        Assert.Equal(0, stream.Measurements!.WithheldByReason.ModeTransition);
        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.esbr-not-decoded" or "decode.not-possible");
    }

    [Fact]
    public void AFrameOfTheHarmonicTransposerIsWithheldAndCounted()
    {
        Report report = Analyze("xaac-esbr-2-1.m4a");

        Finding finding = Assert.Single(report.Findings, f => f.Code == "decode.esbr-not-decoded");
        Assert.Contains("the harmonic transposer", finding.Message);
    }

    // A mono PVC frame whose first run of prediction filter ids is 16 slots long (div_mode 1, length bits 1111) fills libxaac's 17 ids up to the last; the 16 of the record must hold the
    // run, and the walk must not throw (it did: the run's id was written at index 16).
    [Fact]
    public void APvcRunOfSixteenSlotsFillsTheIdsWithoutOverflowing()
    {
        // position 0, no variable border, one noise floor of inverse filter mode 0, div_mode 1, noise mode 0, first id 5, run length 16, the id after the run 9, then zeros.
        string text = "0000" + "0" + "00" + "001" + "0" + "0000101" + "1111" + "0001001";
        text += new string('0', 400);
        byte[] data = new byte[text.Length / 8];
        for (int i = 0; i < data.Length * 8; i++)
        {
            if (text[i] == '1')
            {
                data[i / 8] |= (byte)(0x80 >> (i % 8));
            }
        }

        var header = new SbrHeader { PvcMode = 1, AmpRes = 1, Bands = new SbrBands(8, 40, 20, 12, 1) };
        var bits = new AacBits(data, 0, data.Length * 8);
        int[] record = new int[SbrRecord.Ps];
        int[] figures = new int[32];

        _ = Sbr.ReadUsac(ref bits, header, pair: false, harmonic: false, interTes: false, independent: true, figures, record);

        int[] ids = record.AsSpan(SbrRecord.FirstChannel + SbrRecord.PvcIds, 16).ToArray();
        Assert.All(ids, id => Assert.Equal(5, id));
    }

    // The units of an audio pre-roll element are decoded only where the unit primes the state: a pre-roll unit's PVC or harmonic frame withholds the access unit only then.
    [Theory]
    [InlineData(false, null)]
    [InlineData(true, "the harmonic transposer")]
    public void APreRollUnitsHarmonicFrameCountsOnlyWhereTheUnitPrimes(bool primes, string? expected)
    {
        int[] record = new int[BlockRecord.Stride * 3];
        record[BlockRecord.SbrSlots] = 2;
        Span<int> main = record.AsSpan(BlockRecord.Stride, BlockRecord.Stride);
        main[SbrRecord.Valid] = 1;
        main[SbrRecord.IsUsac] = 1;
        main[SbrRecord.Unit] = 0;
        main[SbrRecord.FirstChannel + SbrRecord.PatchingMode] = 1;
        Span<int> preRoll = record.AsSpan(2 * BlockRecord.Stride, BlockRecord.Stride);
        preRoll[SbrRecord.Valid] = 1;
        preRoll[SbrRecord.IsUsac] = 1;
        preRoll[SbrRecord.Unit] = 1;
        preRoll[SbrRecord.FirstChannel + SbrRecord.PatchingMode] = 0;

        Assert.Equal(expected, UsacFrameDecoder.Unsupported(record, 1, primes));
    }

    // More SBR payloads than the record holds is an overflow, so the access unit is not decoded instead of decoding without SBR.
    [Fact]
    public void MoreSbrPayloadsThanTheRecordHoldsIsAnOverflow()
    {
        var store = new RecordStore();
        for (int i = 0; i < 16; i++)
        {
            Assert.False(store.BeginSbr(i).IsEmpty);
        }

        Assert.False(store.IsOverflow);
        Assert.True(store.BeginSbr(16).IsEmpty);
        Assert.True(store.IsOverflow);
    }

    // The two derived files set bs_sbr_preprocessing and inter-TES in a copy-up stream (make_usac_fixtures.py --derive); the walk reads them, so the decoder's adjuster and generator run
    // them (the PCM of the decode goldens, and libxaac's within 1 LSB for the first channel, crosscheck_usac_pcm.py).
    [Theory]
    [InlineData("xaac-esbr-tools.m4a")]
    [InlineData("xaac-esbr-tools-mono.m4a")]
    public void TheDerivedFilesUseInterTesAndPreprocessing(string name)
    {
        Report report = Analyze(name);

        Assert.Contains(Descendants(report.Root), n => n.Name == "Inter-TES" && n.Value?.ToString() is { } text && !text.StartsWith("0", StringComparison.Ordinal));
        Assert.Contains(Descendants(report.Root), n => n.Name == "HasPreprocessing" && n.Value?.ToString()?.Contains("rue", StringComparison.Ordinal) == true);
    }

    private static IEnumerable<Node> Descendants(Node node)
    {
        yield return node;
        foreach (Node child in node.Children)
        {
            foreach (Node below in Descendants(child))
            {
                yield return below;
            }
        }
    }
}
