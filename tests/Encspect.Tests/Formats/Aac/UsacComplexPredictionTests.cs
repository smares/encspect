using Encspect.Core;
using Encspect.Formats.Aac;
using Encspect.Formats.Aac.Decoding;
using Encspect.Host;

namespace Encspect.Tests.Formats.Aac;

// Complex prediction's coefficients are coded as differences that add up without bound in a crafted stream, so the record keeps them as full ints and the decoder reads them so: a coefficient
// of 70,000 is not the 4,464 that 16 bits would keep (docs/design/usac.md, "As built").
public class UsacComplexPredictionTests
{
    private sealed class SettingDecoder(int real, int imaginary) : IDecoder
    {
        private readonly UsacDecoder _inner = new();

        public string Id => _inner.Id;

        public bool DeclaresChecksums => _inner.DeclaresChecksums;

        public long WorkPerInputByte => _inner.WorkPerInputByte;

        public IFrameDecoder Open(DecodeContext context)
        {
            var wrapped = new DecodeContext(context.Setup, context.CancellationToken, context.AddFinding, context.DeclareOutput, context.AddWork, () => context.LentBuffers, context.Withhold, context.WithholdFromMeasurements);
            return new Frames(_inner.Open(wrapped), wrapped, real, imaginary);
        }

        private sealed class Frames(IFrameDecoder inner, DecodeContext context, int real, int imaginary) : IFrameDecoder
        {
            public int Decode(in CodedFrame frame)
            {
                Span<int> record = context.LentBuffers.Narrow;
                int slots = record[BlockRecord.Slots];
                for (int s = 0; s < slots; s++)
                {
                    Span<int> slot = record.Slice(s * BlockRecord.Stride, BlockRecord.Stride);
                    if (slot[BlockRecord.Kind] == BlockRecord.KindPairFirst && slot[BlockRecord.MsMask] == 3)
                    {
                        slot[BlockRecord.UsacStereo] |= BlockRecord.UsacFlagComplexCoefficients;
                        for (int g = 0; g < 8; g++)
                        {
                            for (int sfb = 0; sfb < 64; sfb++)
                            {
                                slot[BlockRecord.MidSide + (g * 64) + sfb] = 1;
                                slot[BlockRecord.Codebooks + (g * 64) + sfb] = real;
                                slot[BlockRecord.UsacAlphaImaginary + (g * 32) + (sfb >> 1)] = imaginary;
                            }
                        }
                    }
                }

                return inner.Decode(frame);
            }

            public IReadOnlyList<ChecksumResult> Finish(DecodeEnd end) => inner.Finish(end);
        }
    }

    private static string Hash(int real, int imaginary)
    {
        var sink = new PcmHashSink();
        var analyzer = new Analyzer(DefaultParsers.Tags, DefaultParsers.Formats, DefaultParsers.Codecs, [new SettingDecoder(real, imaginary)]);
        var options = new AnalysisOptions { Decoding = new DecodeOptions { Output = stream => { sink.Format(stream.Format); return sink; } } };
        using FileStream file = File.OpenRead(Path.Combine(Fixtures.FixtureDirectory, "aac", "xaac-fd-1024.m4a"));
        analyzer.Analyze("xaac-fd-1024.m4a", file, options);
        return sink.Hash();
    }

    [Fact]
    public void ACoefficientBeyondSixteenBitsIsNotWrapped()
    {
        string large = Hash(70_000, 70_000);
        Assert.Equal(large, Hash(70_000, 70_000));
        Assert.NotEqual(large, Hash(70_000 - 65_536, 70_000 - 65_536));
        Assert.NotEqual(large, Hash(70_000 - 65_536, 70_000));
    }
}
