using System.Collections;
using System.Reflection;
using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Support;

// How a unit of a stream is damaged.
internal enum DamageKind
{
    // The decoder is not handed the unit, and the next one follows a gap, as after a unit the parser could not read.
    LostUnit,

    // The container lost the packet: the codec parser gets the next one after a gap.
    LostPacket,

    // Bits of the packet are flipped, and the container's checksum over it fails, as an Ogg page's or a Matroska element's.
    FailedPacket,

    // The unit's bytes in the file are zeros.
    ZeroedUnit,

    // Bits of the unit are flipped in the file, which the format's own checksums show, or nothing does.
    FlippedUnit,
}

internal readonly record struct Damage(DamageKind Kind, int Unit, int Seed);

// What one damage did to the measured audio, in LSB of 16 bits and samples per channel. Largest is over the measured samples; LargestInStep the same with the noise generators and the phases of generated
// sines of the undamaged decode set to the damaged one's at every unit, which leaves only what the rule covers (equal to Largest where that already holds). Need: from the end of the damaged unit to
// the last written sample past the bound, measured or not. LeftOut: the samples the undamaged decode measures and this one does not, without the damaged unit's own.
internal sealed record DamageOutcome(Damage Damage, bool IsRevealed, double Largest, double LargestInStep, int LastPast, int Need, int LeftOut, int FirstUnit);

// Losses and failed checksums of single units of a file, each decoded and compared with the undamaged decode at the same positions (docs/design/measured-bound.md). The damage goes in where it
// arises: at the decoder, in the packets a container hands on, or in the file.
internal sealed class DamageBench
{
    private const double Bound = DamageRule.MaximumLsb;

    // The state that generated noise and the phase of generated sines come from, by the declaring type's name and the field: the rule does not cover what a shift of it changes.
    private static readonly HashSet<string> GeneratorFields =
    [
        "Narrowband._seed", "Subband._seed", "FrameDecoder._noise", "Eac3Substream._noise", "EnhancedCoupling._noise", "FrameDecoder._first", "FrameDecoder._second", "FrameDecoder._seed",
        "UsacFrameDecoder._seed", "SbrChannel._phaseIndex", "SbrChannel._harmonicIndex", "CeltDecoder._rng", "StdFrameDecoder._noiseState", "StdFrameDecoder._noisePrevious", "Mp3ProChannel._noiseIndex",
    ];

    private readonly string _name;
    private readonly byte[] _file;
    private readonly string _codec;
    private readonly Run _intact;

    public DamageBench(string name, byte[] file, string codec)
    {
        _name = name;
        _file = file;
        _codec = codec;
        _intact = Decode(file, null, null);
    }

    public int Units => _intact.Frames.Count;

    public int SampleRate => _intact.SampleRate;

    public int Packets => _intact.Packets;

    public long Samples => _intact.Frames.Count == 0 ? 0 : _intact.Frames[^1].First + _intact.Frames[^1].Samples;

    private sealed record Frame(long First, int Samples, IReadOnlyList<ByteRange> Ranges, bool IsFailed, bool FollowsGap)
    {
        public Dictionary<string, object>? Before { get; init; }

        public Dictionary<string, object>? After { get; set; }
    }

    // One decode: per channel the samples by position, and per position 0 where nothing is written, 1 where it is and is measured, 2 where the measurements leave it out.
    private sealed class Run : IPcmSink
    {
        public List<Frame> Frames { get; } = [];

        public float[][] Pcm { get; private set; } = [];

        public byte[] Marks { get; private set; } = [];

        public List<(long From, long To)> LeftOut { get; } = [];

        public int SampleRate { get; set; }

        public int Packets { get; set; }

        public long Length { get; private set; }

        public void Write(PcmBlock block)
        {
            int end = checked((int)block.Position + block.Length);
            if (Pcm.Length < block.Channels || Marks.Length < end)
            {
                int size = Math.Max(Marks.Length, Math.Max(end, Marks.Length * 2));
                float[][] grown = [.. Enumerable.Range(0, Math.Max(block.Channels, Pcm.Length)).Select(_ => new float[size])];
                for (int c = 0; c < Pcm.Length; c++)
                {
                    Pcm[c].CopyTo(grown[c], 0);
                }

                Pcm = grown;
                byte[] marks = new byte[size];
                Marks.CopyTo(marks, 0);
                Marks = marks;
            }

            for (int c = 0; c < block.Channels; c++)
            {
                Span<float> target = Pcm[c].AsSpan((int)block.Position, block.Length);
                if (block.Format == SampleFormat.Integer)
                {
                    ReadOnlySpan<int> integers = block.IntegerChannel(c);
                    for (int i = 0; i < target.Length; i++)
                    {
                        target[i] = integers[i] / 32768f;
                    }
                }
                else
                {
                    block.Floats.Slice(c * block.Stride, block.Length).CopyTo(target);
                }
            }

            Marks.AsSpan((int)block.Position, block.Length).Fill(1);
            Length = Math.Max(Length, end);
        }

        public void End(long samples)
        {
            foreach ((long from, long to) in LeftOut)
            {
                for (long i = from; i < Math.Min(to, Length); i++)
                {
                    Marks[i] = Marks[i] == 0 ? (byte)0 : (byte)2;
                }
            }
        }
    }

    // Generator state for the units of an undamaged decode, by the unit's position in it.
    private sealed record Steps(Dictionary<long, Dictionary<string, object>> Before);

    private Run Decode(byte[] file, Damage? damage, Steps? steps, bool keepsState = false)
    {
        var run = new Run();
        IDecoder[] decoders = [.. DefaultParsers.Decoders.Select(d => d.Id == _codec ? new Watched(d, run, damage is { Kind: DamageKind.LostUnit } lost ? lost.Unit : -1, steps, keepsState) : d)];
        ICodecParser[] codecs = [.. DefaultParsers.Codecs.Select(c => new DamagedPackets(c, run, damage))];
        var analyzer = new Analyzer(DefaultParsers.Tags, DefaultParsers.Formats, codecs, decoders);
        int sinks = 0;
        Report report = analyzer.Analyze(_name, new MemoryStream(file), new AnalysisOptions
        {
            Decoding = new DecodeOptions { Output = stream => stream.CodecId == _codec && sinks++ == 0 ? run : null },
        });
        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed" or "decode.budget-exceeded");
        run.End(0);
        return run;
    }

    public DamageOutcome Apply(Damage damage)
    {
        byte[] file = _file;
        if (damage.Kind is DamageKind.ZeroedUnit or DamageKind.FlippedUnit)
        {
            file = [.. _file];
            long[] bytes = [.. _intact.Frames[damage.Unit].Ranges.SelectMany(r => Enumerable.Range(0, (int)r.Length).Select(i => r.Offset + i))];
            if (damage.Kind == DamageKind.ZeroedUnit)
            {
                Array.ForEach(bytes, at => file[at] = 0);
            }
            else
            {
                Flip(file, bytes, damage.Seed);
            }
        }

        Run damaged = Decode(file, damage, null, keepsState: true);
        int unit = UnitOf(damage, damaged);
        Frame hit = _intact.Frames[unit];
        bool isRevealed = damaged.Frames.Any(f => f.IsFailed && !_intact.Frames.Any(i => i.IsFailed && i.First == f.First)) || damaged.Frames.Count(f => f.FollowsGap) != _intact.Frames.Count(f => f.FollowsGap)
            || damaged.Frames.Count != _intact.Frames.Count;
        long shift = ShiftOf(damaged, _intact, hit);
        DamageOutcome plain = Compare(damage, damaged, _intact, hit, shift, unit) with { IsRevealed = isRevealed };
        if (plain.Largest <= Bound && plain.Need <= plain.LeftOut)
        {
            return plain;
        }

        // The undamaged decode again, with the generators at each unit where the damaged one's are. After a gap that is the state before the unit or, where the decoder starts over, its first.
        double best = plain.Largest;
        int need = plain.Need;
        int last = plain.LastPast;
        foreach (bool startsOver in damaged.Frames.Any(f => f.FollowsGap) ? new[] { true, false } : [false])
        {
            var before = new Dictionary<long, Dictionary<string, object>>();
            foreach (Frame f in damaged.Frames.Where(f => f.First + shift >= hit.First + hit.Samples && f.Before is { Count: > 0 }))
            {
                before[f.First + shift] = f.FollowsGap && startsOver ? damaged.Frames[0].Before! : f.Before!;
            }

            if (before.Count == 0)
            {
                break;
            }

            DamageOutcome inStep = Compare(damage, damaged, Decode(_file, null, new Steps(before)), hit, shift, unit);
            if (inStep.Largest < best || (inStep.Largest == best && inStep.Need < need))
            {
                (best, need, last) = (inStep.Largest, inStep.Need, inStep.LastPast);
            }
        }

        return plain with { LargestInStep = best, Need = need, LastPast = last };
    }

    // Between one and four flipped bits, half of the time among the first 40 bytes, where the headers and the side information are.
    private static void Flip(byte[] data, long[] at, int seed)
    {
        var random = new Random(seed);
        int reach = random.Next(2) == 0 ? Math.Min(at.Length, 40) : at.Length;
        for (int flips = 1 + random.Next(4); flips > 0 && reach > 0; flips--)
        {
            data[at[random.Next(reach)]] ^= (byte)(1 << random.Next(8));
        }
    }

    // The unit of the undamaged stream that the damage hit; a packet's is the first one that comes of it.
    private int UnitOf(Damage damage, Run damaged)
    {
        if (damage.Kind is not (DamageKind.LostPacket or DamageKind.FailedPacket))
        {
            return damage.Unit;
        }

        int failed = damaged.Frames.FindIndex(f => f.IsFailed);
        int differs = failed >= 0 ? failed : damaged.Frames.FindIndex(f => f.FollowsGap);
        return Math.Clamp(differs < 0 ? damaged.Frames.Count : differs, 0, _intact.Frames.Count - 1);
    }

    // How far the units after the damage moved: 0 where the positions run on over a lost unit, the unit's samples where they went with it.
    private static long ShiftOf(Run damaged, Run intact, Frame hit)
    {
        long best = 0;
        double fewest = double.MaxValue;
        long from = Math.Max(hit.First, Math.Min(damaged.Length, intact.Length) - 65536);
        foreach (long shift in new[] { 0L, hit.Samples, 2L * hit.Samples, -hit.Samples }.Distinct())
        {
            double apart = 0;
            int compared = 0;
            for (long i = from; i < damaged.Length && i + shift < intact.Length; i++)
            {
                if (i + shift >= 0 && damaged.Marks[i] != 0 && intact.Marks[i + shift] != 0)
                {
                    apart += Math.Min(1, Math.Abs(damaged.Pcm[0][i] - intact.Pcm[0][i + shift]) * 1024);
                    compared++;
                }
            }

            if (compared > 0 && (apart / compared) + (shift == 0 ? 0 : 1e-6) < fewest)
            {
                fewest = (apart / compared) + (shift == 0 ? 0 : 1e-6);
                best = shift;
            }
        }

        return best;
    }

    private static DamageOutcome Compare(Damage damage, Run damaged, Run intact, Frame hit, long shift, int unit)
    {
        double largest = 0;
        long last = -1;
        long need = -1;
        int channels = Math.Min(damaged.Pcm.Length, intact.Pcm.Length);
        int leftOut = 0;
        long end = hit.First + hit.Samples;
        for (long i = 0; i < intact.Length; i++)
        {
            if (intact.Marks[i] == 0)
            {
                continue;
            }

            // Before the damage the positions are the same.
            long at = i < hit.First ? i : i - shift;
            byte mark = at < 0 || at >= damaged.Length || (at < hit.First && i >= hit.First) ? (byte)0 : damaged.Marks[at];
            if (mark != 1 && intact.Marks[i] == 1 && (i < hit.First || i >= end))
            {
                leftOut++;
            }

            if (mark == 0)
            {
                continue;
            }

            double apart = 0;
            for (int c = 0; c < channels; c++)
            {
                apart = Math.Max(apart, Math.Abs(damaged.Pcm[c][at] - (double)intact.Pcm[c][i]));
            }

            apart *= 32768.0;
            if (apart > Bound)
            {
                need = i;
                last = mark == 1 ? i : last;
            }

            if (mark == 1)
            {
                largest = Math.Max(largest, apart);
            }
        }

        return new DamageOutcome(damage, true, largest, largest, last < 0 ? 0 : (int)(last + 1 - end), need < end ? 0 : (int)(need + 1 - end), leftOut, unit);
    }

    // Hands the packets of the damaged stream on without the one lost, or with the bits of the one that fails flipped.
    private sealed class DamagedPackets(ICodecParser real, Run run, Damage? damage) : ICodecParser
    {
        private static readonly FieldInfo Packets = typeof(CodecContext).GetField("<Packets>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!;

        public string Id => real.Id;

        public bool Recognizes(ByteReader payload) => real.Recognizes(payload);

        public void Parse(CodecContext context)
        {
            if (context.Packets is { } packets && run.Packets == 0)
            {
                Packets.SetValue(context, Damaged(packets));
            }

            real.Parse(context);
        }

        private IEnumerable<MappedBytes> Damaged(IEnumerable<MappedBytes> packets)
        {
            bool isLost = false;
            foreach (MappedBytes packet in packets)
            {
                int index = run.Packets++;
                if (damage is { } d && index == d.Unit && d.Kind == DamageKind.LostPacket)
                {
                    isLost = true;
                }
                else if (damage is { Kind: DamageKind.FailedPacket } f && index == f.Unit)
                {
                    byte[] data = packet.Data.ToArray();
                    Flip(data, [.. Enumerable.Range(0, data.Length).Select(i => (long)i)], f.Seed);
                    yield return Copy(packet, data, followsGap: packet.FollowsGap, fails: true);
                }
                else
                {
                    yield return isLost ? Copy(packet, packet.Data, followsGap: true, packet.FailsChecksum) : packet;
                    isLost = false;
                }
            }
        }

        private static MappedBytes Copy(MappedBytes packet, ReadOnlyMemory<byte> data, bool followsGap, bool fails) => new(data, packet.FileRanges(), packet.FileEnd)
        {
            EndPosition = packet.EndPosition,
            EndPositionField = packet.EndPositionField,
            IsEndOfStream = packet.IsEndOfStream,
            FollowsGap = followsGap,
            IsCut = packet.IsCut,
            IsSyncSample = packet.IsSyncSample,
            RollDistance = packet.RollDistance,
            FailsChecksum = fails,
        };
    }

    // Records the units a decoder is handed and what it leaves out, and loses one of them.
    private sealed class Watched(IDecoder real, Run run, int lost, Steps? steps, bool keepsState) : IDecoder
    {
        public string Id => real.Id;

        public long WorkPerInputByte => real.WorkPerInputByte;

        public bool DeclaresChecksums => real.DeclaresChecksums;

        public IFrameDecoder Open(DecodeContext context)
        {
            if (run.SampleRate != 0)
            {
                return real.Open(context);
            }

            run.SampleRate = -1;
            return new Frames(real.Open(new DecodeContext(context.Setup, context.CancellationToken, context.AddFinding, format =>
            {
                run.SampleRate = format.SampleRate;
                return context.DeclareOutput(format);
            }, context.AddWork, () => context.LentBuffers, context.Withhold, (position, samples, reason) =>
            {
                run.LeftOut.Add((position, position + samples));
                context.WithholdFromMeasurements(position, samples, reason);
            }, context.BreakMeasurements)), run, lost, steps, keepsState);
        }

        private sealed class Frames(IFrameDecoder decoder, Run run, int lost, Steps? steps, bool keepsState) : IFrameDecoder
        {
            private bool _isAfterLoss;

            public int Decode(in CodedFrame frame)
            {
                CodedFrame handed = _isAfterLoss ? frame with { FollowsGap = true } : frame;
                _isAfterLoss = run.Frames.Count == lost;
                if (steps is not null && steps.Before.TryGetValue(frame.FirstSample, out Dictionary<string, object>? before))
                {
                    Generators.Set(decoder, before);
                }

                run.Frames.Add(new Frame(frame.FirstSample, frame.Samples, frame.Bytes.FileRanges(), frame.FailsChecksum, handed.FollowsGap) { Before = keepsState ? Generators.Get(decoder) : null });
                if (_isAfterLoss)
                {
                    return 0;
                }

                // The host leaves out a unit that fails its checksum itself.
                if (frame.FailsChecksum)
                {
                    run.LeftOut.Add((frame.FirstSample, frame.FirstSample + frame.Samples));
                }

                return decoder.Decode(handed);
            }

            public IReadOnlyList<ChecksumResult> Finish(DecodeEnd end) => decoder.Finish(end);
        }
    }

    // The generator state of a decoder, found by walking its objects.
    private static class Generators
    {
        private static readonly Dictionary<Type, FieldInfo[]> Fields = [];

        public static Dictionary<string, object> Get(object decoder)
        {
            var found = new Dictionary<string, object>();
            Walk(decoder, "", [], (owner, field, path) => found[path] = field.GetValue(owner) is Array array ? array.Clone() : field.GetValue(owner)!);
            return found;
        }

        public static void Set(object decoder, Dictionary<string, object> state) => Walk(decoder, "", [], (owner, field, path) =>
        {
            if (state.TryGetValue(path, out object? value))
            {
                field.SetValue(owner, value is Array array ? array.Clone() : value);
            }
        });

        private static void Walk(object at, string path, HashSet<object> seen, Action<object, FieldInfo, string> visit)
        {
            if (!seen.Add(at))
            {
                return;
            }

            if (at is IEnumerable items)
            {
                int index = 0;
                foreach (object? item in items)
                {
                    if (item is not null && IsWalked(item.GetType()))
                    {
                        Walk(item, $"{path}[{index}]", seen, visit);
                    }

                    index++;
                }

                return;
            }

            foreach (FieldInfo field in FieldsOf(at.GetType()))
            {
                string name = $"{path}/{field.Name}";
                if (GeneratorFields.Contains($"{field.DeclaringType!.Name}.{field.Name}"))
                {
                    visit(at, field, name);
                }
                else if (field.GetValue(at) is { } value)
                {
                    Walk(value, name, seen, visit);
                }
            }
        }

        private static FieldInfo[] FieldsOf(Type type)
        {
            lock (Fields)
            {
                if (!Fields.TryGetValue(type, out FieldInfo[]? fields))
                {
                    fields = Fields[type] = [.. type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Where(f => GeneratorFields.Contains($"{type.Name}.{f.Name}") || IsWalked(f.FieldType))];
                }

                return fields;
            }
        }

        // The decoders' own classes and arrays and lists of them.
        private static bool IsWalked(Type type) =>
            type.IsArray ? IsWalked(type.GetElementType()!)
            : type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>) ? IsWalked(type.GetGenericArguments()[0])
            : (type.IsClass || type.IsInterface) && type.Namespace?.EndsWith(".Decoding", StringComparison.Ordinal) == true;
    }
}
