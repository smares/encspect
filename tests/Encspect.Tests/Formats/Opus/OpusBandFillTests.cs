using Encspect.Core;
using Encspect.Tests.Support;

namespace Encspect.Tests.Formats.Opus;

// The shares of CELT bands filled by folding and by noise (decision S32 of docs/design/spectral-analysis.md): a CELT stream has both figures and a SILK stream neither.
public class OpusBandFillTests
{
    private static StreamInfo Analyze(string name) => Fixtures.AnalyzeMpeg(name).Streams.Single();

    [Fact]
    public void A_celt_stream_states_the_shares_of_folded_and_noise_filled_bands()
    {
        StreamInfo stream = Analyze("ogg/external-opusenc-wideband-silk-to-celt.opus");

        foreach (string name in (string[])["Folded Bands", "Noise-Filled Bands"])
        {
            Series series = Assert.Single(stream.Series, s => s.Name == name);
            Assert.Equal("%", series.Unit);
            Assert.All(series.Values.ToArray(), v => Assert.InRange(v, 0, 100));
        }

        Assert.Contains(stream.Series.Single(s => s.Name == "Folded Bands").Values.ToArray(), v => v > 0);
    }

    [Fact]
    public void A_silk_stream_states_neither() =>
        Assert.DoesNotContain(Analyze("ogg/external-libopus-mono-silk-dtx.opus").Series, s => s.Name is "Folded Bands" or "Noise-Filled Bands");
}
