using System.Security.Cryptography;
using Encspect.Core;
using Encspect.Formats.Dts;
using Encspect.Formats.Dts.Decoding.Lossless;
using Encspect.Host;

namespace Encspect.Tests.Formats.Dts;

// The integer core under the lossless extension (docs/design/dts-xll-core.md): the design's check values, which an implementation of its own (scripts/fixtures/dts_integer_core.py,
// scripts/ci/test_dts_integer_core.py) gives too, and the core of committed fixtures, whose samples equal FFmpeg 8.0.1's fixed-point output (-core_only 1 -flags +bitexact).
public class DtsIntegerCoreTests
{
    private static string Hash(ReadOnlySpan<int> values)
    {
        var bytes = new byte[values.Length * 4];
        for (int i = 0; i < values.Length; i++)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(i * 4), values[i]);
        }

        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    // "Check values", "Filter banks": s starts at 1, s = (s * 1103515245 + 12345) mod 2^31, value = ((s >> 8) mod (2r + 1)) - r.
    private static int[] Generated(int count, int r)
    {
        long s = 1;
        var values = new int[count];
        for (int i = 0; i < count; i++)
        {
            s = ((s * 1103515245) + 12345) % (1L << 31);
            values[i] = (int)((s >> 8) % ((2 * r) + 1)) - r;
        }

        return values;
    }

    [Theory]
    [InlineData("Perfect", "11d8c2259b564f0084f3e530bad18b6d908a92aedfacb8879493a2bd2335bb11")]
    [InlineData("NonPerfect", "c0409159fbebc772abf0708151f1451a48a56658d8319cd4d0203f7c7bc5ee47")]
    [InlineData("Wide", "04c118b89c9f233537d40d15028daf12d1368730a795b4bf66afdb0262db42e2")]
    [InlineData("Lfe", "ab12a0b2df2b222c9a229f0e25f700d5bea67c40529547aca72dabe816465b22")]
    [InlineData("JointFactor", "2f0905aa99e7f414115081eeb0aeee86d5ddc495c0ca33fee0d434464d3a0940")]
    public void TheTablesHaveTheCheckValues(string name, string hash)
    {
        ReadOnlySpan<int> table = name switch
        {
            "Perfect" => CoreTableData.Perfect,
            "NonPerfect" => CoreTableData.NonPerfect,
            "Wide" => CoreTableData.Wide,
            "Lfe" => CoreTableData.Lfe,
            _ => CoreTableData.JointFactor,
        };
        Assert.Equal(hash, Hash(table));
    }

    [Theory]
    [InlineData(32, true, 60_000, new[] { 70096, -48620, 73237, 161960 }, "cec4a2322df4c1d3694fab43b228eb5ddccf35f72596d6515a26d78e49ddd9b3")]
    [InlineData(32, false, 60_000, new[] { 91475, -65599, 98290, 146162 }, "a7595191552f2a88f3e65fcd879d5eb7139080059d91c8b02dcdfb6ddd9e657c")]
    [InlineData(64, true, 60_000, new[] { 35338, 117554, 17136, -112728 }, "a8bb8c3d5ebe3c2ef51b3e78b4ebedbcda0ef5728ff168ce55a59048a2a7b949")]
    [InlineData(32, true, 480_000, new[] { -2559856, 1876133, -594948, -2271398 }, "80d904c9f15e8145f2c3d5b4cca0459f7e66d1e2a4c927a671c53ea90164a3ae")]
    [InlineData(32, false, 480_000, new[] { -2354630, 1839141, -846882, -2157131 }, "d8aea8e6c70544e58cd316aeb9b14e423b1dbc7f8d5eac5f529a9c92bc519d51")]
    [InlineData(64, true, 480_000, new[] { -2453492, -1556487, 989248, 1970223 }, "1535cf4eed915175cff45d3f5b4fc103fdb17efeab293618242b6dc5afb09f90")]
    public void TheFilterBanksHaveTheCheckValues(int size, bool isPerfect, int range, int[] first, string hash)
    {
        const int Slots = 64;
        int[] input = Generated(Slots * 32, range);
        var history = new int[IntegerSynthesis.Slots * 2 * size];
        var carried = new long[size];
        var output = new int[Slots * size];
        ReadOnlySpan<int> taps = size == 64 ? CoreTableData.Wide : isPerfect ? CoreTableData.Perfect : CoreTableData.NonPerfect;
        int at = 0;
        for (int t = 0; t < Slots; t++)
        {
            at = (at + IntegerSynthesis.Slots - 1) % IntegerSynthesis.Slots;
            IntegerSynthesis.Run(input.AsSpan(t * 32, 32), history, carried, at, taps, output.AsSpan(t * size, size));
        }

        Assert.Equal(first, output[(20 * size)..((20 * size) + 4)]);
        Assert.Equal(hash, Hash(output));
    }

    // A frame in the planes of LentLayout, as the walker would fill them: the header of every plane and the subframes' lengths.
    private sealed class Planes
    {
        private readonly int _channels;
        private readonly int _stride;
        private readonly int[] _values;

        public Planes(int primary, bool hasLfe, params int[] subsubframes)
        {
            _channels = primary + (hasLfe ? 1 : 0);
            _stride = LentLayout.Stride(subsubframes.Length);
            _values = new int[_channels * _stride];
            for (int channel = 0; channel < _channels; channel++)
            {
                Span<int> plane = Plane(channel);
                plane[0] = primary;
                plane[1] = subsubframes.Length;
                plane[5] = 1;
                plane[9] = hasLfe ? 2 : 0;
                plane[14] = hasLfe ? 1 : 0;
                for (int sf = 0; sf < subsubframes.Length; sf++)
                {
                    plane[LentLayout.Subframe(sf)] = subsubframes[sf];
                }
            }
        }

        public Span<int> Plane(int channel) => _values.AsSpan(channel * _stride, _stride);

        public int[] Decode(IntegerCore core, int samples)
        {
            var output = new int[_channels * samples];
            Assert.Equal(samples, core.Decode(new SampleBuffers(_values, default, _channels, _stride), output, samples));
            return output;
        }
    }

    // "Check values", "LFE channel": 64 decimated values of the generator with r = 127 and the scale factor 2512.
    [Fact]
    public void TheLfeChannelHasTheCheckValues()
    {
        int[] decimated = Generated(64, 127);
        var planes = new Planes(0, true, 4, 4, 4, 4);
        int index = SubframeTables.ScaleFactor7.IndexOf(2512);
        for (int sf = 0; sf < 4; sf++)
        {
            planes.Plane(0)[LentLayout.Subframe(sf) + 3] = index;
            decimated.AsSpan(sf * 16, 16).CopyTo(planes.Plane(0)[LentLayout.LfeAt(sf)..]);
        }

        int[] output = planes.Decode(new IntegerCore(0, true, false), 64 * 64);

        Assert.Equal([8954, 9015, 9079, 9140], output[640..644]);
        Assert.Equal("fd1f87465460f07fe111e36eee289ee0573849d84b673e3e0178277f82df0e92", Hash(output));
    }

    // C.3.4 as FFmpeg applies it: a channel copies from the channel JOINX names, whether that comes before or after it.
    [Fact]
    public void AJointSubbandIsTheSourceTimesTheFactorAlsoFromALaterChannel()
    {
        const int Source = 100_000;
        const int Index = 30;
        var planes = new Planes(2, false, 2);
        planes.Plane(0)[4] = 2;
        planes.Plane(0)[LentLayout.MetaAt(0, 5)] = LentLayout.Joint;
        planes.Plane(0)[LentLayout.MetaAt(0, 5) + 6] = Index;
        int meta = LentLayout.MetaAt(0, 5);
        planes.Plane(1)[meta] = LentLayout.Vq;
        planes.Plane(1)[meta + 4] = Source;

        int[] output = planes.Decode(new IntegerCore(2, false, false), 16 * 32);

        var expected = new int[2][];
        ReadOnlySpan<sbyte> vector = Encspect.Formats.Dts.Decoding.VectorData.HighFrequency[..32];
        for (int channel = 0; channel < 2; channel++)
        {
            var history = new int[IntegerSynthesis.Slots * 64];
            var carried = new long[32];
            expected[channel] = new int[16 * 32];
            int at = 0;
            for (int t = 0; t < 16; t++)
            {
                var slot = new int[32];
                int value = (int)IntegerSynthesis.R((long)Source * vector[t], 4);
                slot[5] = channel == 1 ? value : (int)IntegerSynthesis.R((long)value * CoreTableData.JointFactor[Index], 17);
                at = (at + IntegerSynthesis.Slots - 1) % IntegerSynthesis.Slots;
                IntegerSynthesis.Run(slot, history, carried, at, CoreTableData.Perfect, expected[channel].AsSpan(t * 32, 32));
            }
        }

        Assert.Equal(expected[0], output[..(16 * 32)]);
        Assert.Equal(expected[1], output[(16 * 32)..]);
    }

    [Fact]
    public void ResetReturnsTheStateToTheStart()
    {
        var planes = new Planes(1, true, 2);
        planes.Plane(0)[LentLayout.MetaAt(0, 0)] = LentLayout.Vq;
        planes.Plane(0)[LentLayout.MetaAt(0, 0) + 4] = 50_000;
        planes.Plane(1)[LentLayout.LfeAt(0)] = 100;
        planes.Plane(1)[LentLayout.Subframe(0) + 3] = 60;
        var core = new IntegerCore(1, true, true);

        int[] first = planes.Decode(core, 16 * 64);
        Assert.NotEqual(first, planes.Decode(core, 16 * 64));
        core.Reset();

        Assert.Equal(first, planes.Decode(core, 16 * 64));
    }

    [Theory]
    [InlineData(1_000, false)]
    [InlineData(8_000_000, true)]
    public void ASlotOf64SubbandsBeyondTheKnownRangeIsSeen(int scale, bool isOverflowing)
    {
        // The vector of D.10.2 whose first element is the largest.
        int index = Enumerable.Range(0, 1024).MaxBy(v => Math.Abs((int)Encspect.Formats.Dts.Decoding.VectorData.HighFrequency[v * 32]));
        var planes = new Planes(1, false, 1);
        for (int n = 0; n < 32; n++)
        {
            planes.Plane(0)[LentLayout.MetaAt(0, n)] = LentLayout.Vq;
            planes.Plane(0)[LentLayout.MetaAt(0, n) + 4] = scale;
            planes.Plane(0)[LentLayout.SamplesAt(0, n)] = index;
        }

        var core = new IntegerCore(1, false, true);
        planes.Decode(core, 8 * 64);

        Assert.Equal(isOverflowing, core.IsOverflowing);
    }

    // "Work units".
    [Theory]
    [InlineData(false, 512 * ((5 * (5 + 48)) + 8))]
    [InlineData(true, 512 * ((5 * (5 + 112)) + 4))]
    public void AFrameCostsTheDesignsUnits(bool isDoubled, int units) => Assert.Equal(units, new IntegerCore(5, true, isDoubled).Units(16));

    [Fact]
    public void AFrameThatIsNotTheStreamsIsRefused()
    {
        var core = new IntegerCore(2, false, false);
        Assert.Throws<InvalidDataException>(() => core.Decode(default, new int[4096], 2048));
        Assert.Throws<InvalidDataException>(() => new Planes(1, false, 2).Decode(core, 16 * 32));
        Assert.Throws<InvalidDataException>(() => new Planes(2, true, 2).Decode(core, 16 * 32));
        Assert.Throws<InvalidDataException>(() => new Planes(2, false, 5).Decode(core, 40 * 32));
        Assert.Throws<InvalidDataException>(() => new Planes(2, false, 4, 4, 4, 4, 4).Decode(core, 160 * 32));
        var lff1 = new Planes(2, true, 2);
        lff1.Plane(0)[9] = 1;
        Assert.Throws<InvalidDataException>(() => lff1.Decode(new IntegerCore(2, true, false), 16 * 32));
    }

    // Runs the integer core on the planes the parser lends a decoder of the core and hashes the samples, channel by channel in each frame's order of samples.
    private sealed class CoreProbe : IDecoder
    {
        private readonly MemoryStream _output = new();

        public string Id => "dts";

        public bool DeclaresChecksums => false;

        public long WorkPerInputByte => 9216;

        public List<string> Problems { get; } = [];

        public IFrameDecoder Open(DecodeContext context) => new Frames(context, this);

        public ReadOnlySpan<int> Samples => System.Runtime.InteropServices.MemoryMarshal.Cast<byte, int>(_output.GetBuffer().AsSpan(0, (int)_output.Length));

        private sealed class Frames(DecodeContext context, CoreProbe probe) : IFrameDecoder
        {
            private readonly int[] _planes = new int[6 * IntegerCore.MaxBlocks * 32];
            private IntegerCore? _core;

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
                _core ??= new IntegerCore(header[0], header[14] != 0, false);
                int stride = IntegerCore.MaxBlocks * 32;
                try
                {
                    int samples = _core.Decode(lent, _planes, stride);
                    for (int s = 0; s < samples; s++)
                    {
                        for (int c = 0; c < context.Setup.Channels; c++)
                        {
                            probe._output.Write(BitConverter.GetBytes(_planes[(c * stride) + s]));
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

    private static CoreProbe Probe(byte[] data)
    {
        var probe = new CoreProbe();
        var analyzer = new Analyzer(DefaultParsers.Tags, DefaultParsers.Formats, DefaultParsers.Codecs, [probe]);
        analyzer.Analyze("core.dts", new MemoryStream(data), new AnalysisOptions { Decoding = new DecodeOptions { Output = _ => null } });
        return probe;
    }

    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(Fixtures.FixtureDirectory, "dts", name));

    // The samples are FFmpeg 8.0.1's (its channels put into the core's order), little endian 32-bit, all channels of a sample together.
    [Theory]
    [InlineData("subframes-five-one.dts", "4a44a3c1b4dfbd469a376ea8092b99d62adf14554e3961078deb2ca3a300a311")]
    [InlineData("subframes-huffman.dts", "d0ac7f01ba62a21e8b8ccb8e02fb6078776b6815e5888cbc99887fdeaf43c011")]
    [InlineData("subframes-linear.dts", "a4b28cdc94cf5be9a268572541bbc0541e94813eeb32248828352a7d1a468449")]
    [InlineData("subframes-prediction-vector-quantized.dts", "bc2f661a56553008d81b5715a27afdc19edae016b499f464d783905ad4f66bc9")]
    [InlineData("subframes-quantizer-d65.dts", "585fc4c1d2e62962146ab630f4fe47e5678b6388e2ced2b320c421b7171db171")]
    [InlineData("subframes-quantizer-d129.dts", "f8afd5ef911e3b7fb7564bf570ba96031cc4f1bc028640db156fd7bf46141863")]
    [InlineData("external-ffmpeg-5.1-48k-768k.dts", "4be91934af682ab6926541e2d06660d7d070ab8322dec3ddb949378878a09503")]
    [InlineData("external-ffmpeg-stereo-44k-256k.dts", "5a4233784b831fb5cdd8bfd771b13ed7b9e627323dcae4827af93cdad2cc82d3")]
    public void TheCoreOfAFixtureIsFFmpegs(string name, string hash)
    {
        CoreProbe probe = Probe(Fixture(name));

        Assert.Empty(probe.Problems);
        Assert.Equal(hash, Hash(probe.Samples));
    }

    // Damaged frames are refused by the walker or decoded to samples, never by another exception.
    [Theory]
    [InlineData("subframes-five-one.dts")]
    [InlineData("subframes-prediction-vector-quantized.dts")]
    public void DamagedFramesNeverThrowOtherThanForInvalidData(string name)
    {
        byte[] original = Fixture(name);
        var random = new Random(1);
        for (int round = 0; round < 200; round++)
        {
            byte[] data = [.. original];
            for (int i = 0; i < 4; i++)
            {
                data[random.Next(12, data.Length)] ^= (byte)(1 << random.Next(8));
            }

            Assert.Empty(Probe(data).Problems);
        }
    }
}
