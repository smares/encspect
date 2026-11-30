using Encspect.Core;
using Encspect.Formats.Aac;
using Encspect.Host;

namespace Encspect.Tests.Formats.Aac;

// ISO/IEC 14496-3 Table 4.75 gives an ER AAC ELD stream's SBR data no place in its extension payloads: aac-eld-sbr-border-beyond-slots.bin holds one there (the input the fuzzer broke
// the decoder with), and it is reported without touching the stream's own low delay SBR.
public class AacEldExtensionTests
{
    private static Report Analyze()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "fuzz", "aac-eld-sbr-border-beyond-slots.bin"));
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => new NullSink() } };
        return Analyzer.CreateDefault().Analyze("eld.m4a", new MemoryStream(file, writable: false), options);
    }

    private sealed class NullSink : IPcmSink
    {
        public void Write(PcmBlock block)
        {
        }

        public void End(long samples)
        {
        }
    }

    [Fact]
    public void An_SBR_payload_in_an_extension_payload_is_reported_and_not_decoded_as_the_streams_SBR()
    {
        Report report = Analyze();

        Assert.Contains(report.Findings, f => f.Code == "aac.sbr-in-eld-extension");
        Assert.DoesNotContain(report.Findings, f => f.Code is "aac.ps-signaled-absent" or "decode.failed" or "parse.failed");
    }

    // ldSbrPresentFlag alone says that er_low_delay_sbr_block follows the elements: an ELDSpecificConfig with the flag at 0 and a backward compatible SBR extension (1.6.2.1) after it
    // signals SBR that has no data: it is reported and not taken as SBR, and the block still ends with the elements.
    [Fact]
    public void A_backward_compatible_SBR_signal_does_not_give_an_ELD_stream_low_delay_SBR()
    {
        // 31 + 7 (ELD), 24 kHz, mono, frame length 512, no resilience, ldSbrPresentFlag 0, terminator, epConfig 0, then 0x2B7, object type 5, SBR present, 24 kHz.
        string bits = "11111" + "000111" + "0110" + "0001" + "0" + "000" + "0" + "0000" + "00" + "01010110111" + "00101" + "1" + "0110";
        byte[] bytes = new byte[(bits.Length + 7) / 8];
        for (int i = 0; i < bits.Length; i++)
        {
            if (bits[i] == '1')
            {
                bytes[i / 8] |= (byte)(0x80 >> (i % 8));
            }
        }

        var findings = new List<string>();
        AacConfig? config = AudioSpecificConfig.Parse(new MappedBytes(bytes, 0), new Node("config", 0, 0), (_, code, _, _) => findings.Add(code));

        Assert.NotNull(config);
        Assert.Equal(39, config.ObjectType);
        Assert.Contains("aac.eld-sbr-signal-without-low-delay-sbr", findings);
        Assert.NotEqual(true, config.Sbr);
        Assert.NotEqual(true, config.Ps);
        Assert.False(config.HasLowDelaySbr);
        Assert.False(new StreamSetup(config).HasLowDelaySbr);
        var setup = new StreamSetup(config);
        Assert.False(setup.HasLowDelaySbr);
        Assert.Equal(0, setup.LowDelaySbrTimeSlots);
    }

    // The block's CRC (EXT_SBR_DATA_CRC) of a misplaced payload is reported, but it is no checksum of the stream: nothing counts it and no output is withheld for it.
    [Fact]
    public void The_CRC_of_a_misplaced_payload_is_reported_and_not_counted()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "fuzz", "aac-eld-sbr-border-beyond-slots.bin"));
        file[0x39D] = 0xFD; // the payload's extension type 13 becomes 14 (EXT_SBR_DATA_CRC), which puts a 10-bit CRC first
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => new NullSink() } };
        Report report = Analyzer.CreateDefault().Analyze("eld.m4a", new MemoryStream(file, writable: false), options);

        Assert.Contains(report.Findings, f => f.Code == "aac.sbr-crc-mismatch");
        Assert.DoesNotContain(report.Streams.Single().Verification!.Checksums, c => c.Name == "SBR CRC-10");
        Assert.DoesNotContain(report.Findings, f => f.Code is "decode.failed" or "parse.failed");
    }
}
