using System.Runtime.InteropServices;
using Encspect.Core;
using Encspect.Formats.Dts;
using Encspect.Formats.Dts.Decoding.Lossless;
using Encspect.Host;

namespace Encspect.PcmDump;

// Runs the integer core (docs/design/dts-xll-core.md) on the planes the parser lends a decoder of the DTS core, in that decoder's place, until the lossless decoder uses it:
// for its cross-check (scripts/fixtures/crosscheck_dts_core.py) and, linked into the tests, for theirs. The samples are kept channel by channel in each sample's order.
internal sealed class IntegerCoreProbe(bool isDoubled = false) : IDecoder
{
    private readonly MemoryStream _output = new();

    public string Id => "dts";

    public bool DeclaresChecksums => false;

    public long WorkPerInputByte => 9216;

    public List<string> Problems { get; } = [];

    public ReadOnlySpan<int> Samples => MemoryMarshal.Cast<byte, int>(_output.GetBuffer().AsSpan(0, (int)_output.Length));

    public IFrameDecoder Open(DecodeContext context) => new Frames(context, this, isDoubled);

    public static IntegerCoreProbe Run(Stream data, bool isDoubled = false)
    {
        var probe = new IntegerCoreProbe(isDoubled);
        var analyzer = new Analyzer(DefaultParsers.Tags, DefaultParsers.Formats, DefaultParsers.Codecs, [probe]);
        analyzer.Analyze("core.dts", data, new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => null } });
        return probe;
    }

    private sealed class Frames(DecodeContext context, IntegerCoreProbe probe, bool isDoubled) : IFrameDecoder
    {
        // The stride of one channel of the most slots at twice the sampling frequency.
        private const int Stride = IntegerCore.MaxBlocks * 64;

        private IntegerCore? _core;
        private int[] _planes = [];

        public IReadOnlyList<ChecksumResult> Finish(DecodeEnd end) => [];

        public int Decode(in CodedFrame frame)
        {
            context.AddWork(1);
            SampleBuffers lent = context.LentBuffers;
            if (frame.IsUnreadable)
            {
                return 0;
            }

            ReadOnlySpan<int> header = lent.Channel(0);
            _core ??= new IntegerCore(header[0], header[14] != 0, isDoubled);
            int channels = context.Setup.Channels;
            if (_planes.Length == 0)
            {
                _planes = new int[channels * Stride];
            }

            try
            {
                int samples = _core.Decode(lent, _planes, Stride);
                for (int s = 0; s < samples; s++)
                {
                    for (int c = 0; c < channels; c++)
                    {
                        probe._output.Write(BitConverter.GetBytes(_planes[(c * Stride) + s]));
                    }
                }
            }
            catch (Exception e) when (e is not InvalidDataException)
            {
                probe.Problems.Add(e.ToString());
            }

            return 0;
        }
    }
}
