using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Formats.Musepack;

public class MusepackEncoderVersionTests
{
    // Versions no committed file carries, written into the encoder info packet of an mpcenc fixture. libmpcdec's name is quoted only up to 116, where it is a
    // release's name; above, it would only add "stable" or "unstable" by the minor number.
    [Theory]
    [InlineData(1, 32, 1, "mpcenc 1.32.1", "version 1.32.1")]
    [InlineData(1, 16, 1, "mpcenc 1.16.1", "version 1.16.1, which libmpcdec reads as Beta 1.16")]
    [InlineData(1, 15, 3, "mpcenc 1.15.3", "version 1.15.3, which libmpcdec reads as Alpha 1.15")]
    public void TheEvidenceOfAnotherVersionSaysWhatThePacketStates(byte major, byte minor, byte build, string name, string ending)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "musepack", "external-mpcenc-standard.mpc"));

        // The packet's key and its one-byte size, then the profile and the version's three bytes (SV8 specification, encoder info).
        int packet = data.AsSpan().IndexOf("EI"u8);
        new byte[] { major, minor, build }.CopyTo(data, packet + 4);

        Report report = Analyzer.CreateDefault().Analyze("version.mpc", new MemoryStream(data));

        StreamInfo stream = Assert.Single(report.Streams);
        Assert.Equal((name, Confidence.Medium), (stream.Encoder, stream.EncoderConfidence));
        Node encoder = Assert.Single(Fixtures.Resolve(stream.Nodes[0], "Encoder"));
        string evidence = encoder.Children.Single(c => c.Name == "Evidence").Value!.ToString();
        Assert.EndsWith(ending, evidence, StringComparison.Ordinal);
    }
}
