using System.Collections;
using System.Reflection;
using Encspect.Core;
using Encspect.Formats.Aac.Decoding;
using Encspect.Formats.MpegAudio.Decoding;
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

    // One frame or pair of frames of GSM 6.10 is zeros, which have no magic nibble; the stream's units are slices of many.
    ZeroedGsmBlock,

    // The file starts Seed bytes into the unit, with bytes that are no audio before them: a stream that starts late.
    CutStart,

    // The file ends inside the unit, after as many of its bytes as Seed picks: at least one, never all.
    CutEnd,

    // The unit's bytes are zeros from a place inside it, which Seed picks, to its end: what is left of its start decodes, and a check there stays as it was.
    ZeroedTail,
}

// Second, where set, is a later unit damaged the same way.
internal readonly record struct Damage(DamageKind Kind, int Unit, int Seed, int Second = 0)
{
    public int[] Hits => Second > 0 ? [Unit, Second] : [Unit];
}

// What one damage did to the measured audio, in LSB of 16 bits and samples per channel. Largest is over the measured samples; LargestInStep the same with the noise generators and the phases of generated
// sines of the undamaged decode set to the damaged one's at every unit, which leaves only what the rule covers (equal to Largest where that already holds). Need: from the end of the damaged unit to
// the last written sample past the bound, measured or not. LeftOut: the samples the undamaged decode measures and this one does not, without the damaged unit's own.
// Unchecked: for a lossless decoder, the measured samples of units that no check can vouch for, whether right or not: those the decoder could not decode, and the one the file ends
// inside, where the check follows the audio it covers.
internal sealed record DamageOutcome(Damage Damage, bool IsRevealed, double Largest, double LargestInStep, long LastPast, long Need, long LeftOut, long Uncompared = 0, long Unchecked = 0);

// Losses and failed checksums of single units of a file, each decoded and compared with the undamaged decode at the same positions (docs/design/measured-bound.md). The damage goes in where it
// arises: at the decoder, in the packets a container hands on, or in the file.
internal sealed class DamageBench
{
    private readonly double _bound;

    // The state that generated noise and the phase of generated sines come from, by the declaring type's name and the field: the rule does not cover what a shift of it changes.
    private static readonly HashSet<string> GeneratorFields =
    [
        "Narrowband._seed", "Narrowband._vocOffset", "Subband._seed", "FrameDecoder._noise", "Eac3Substream._noise", "Eac3Substream._spxNoise", "EnhancedCoupling._noise", "FrameDecoder._first", "FrameDecoder._second", "FrameDecoder._seed",
        "UsacFrameDecoder._seed", "SbrChannel._phaseIndex", "SbrChannel._harmonicIndex", "CeltDecoder._rng", "VoiceFrameDecoder._frameCounter", "StdFrameDecoder._noiseState", "StdFrameDecoder._noisePrevious", "Mp3ProChannel._noiseIndex", "PlusVSynthesis._phase",
    ];

    private readonly string _name;
    private readonly byte[] _file;
    private readonly string _codec;
    private readonly Run _intact;

    // Where set, gets a line per unit of each comparison: its place, that of the damaged stream's unit, the largest difference and how many samples are measured and left out.
    public Action<string>? Trace { get; init; }

    public DamageBench(string name, byte[] file, string codec)
    {
        _name = name;
        _file = file;
        _codec = codec;
        _bound = DamageRule.MaximumFor(codec);
        _intact = Decode(file, null, null);
    }

    // Where set, a packet before the damaged one that is lost as well.
    public int? AlsoLost { get; init; }

    // Where set, the bits (from the unit's or packet's first, the most significant of each byte first) that FlippedUnit and FailedPacket flip, instead of seeded ones.
    public long[]? Bits { get; init; }

    // Units damaged besides the one of the damage: the bit 48 after the start of the bytes SpoiledAt in each is flipped.
    public int[] Spoiled { get; init; } = [];

    public byte[] SpoiledAt { get; init; } = [];

    public int Units => _intact.Frames.Count;

    // The bytes of each unit of the undamaged file.
    public IEnumerable<byte[]> UnitBytes() => _intact.Frames.Select(f => (byte[])[.. f.Ranges.SelectMany(r => _file.Skip((int)r.Offset).Take((int)r.Length))]);

    // A WAV file holds pairs of GSM 6.10 frames in 65 bytes, an AIFF-C file single ones in 33.
    private int GsmBlock => _name.EndsWith(".wav", StringComparison.Ordinal) ? 65 : 33;

    public int GsmBlocks => _codec == "gsm610" ? (int)(_intact.Frames.Sum(f => f.Ranges.Sum(r => r.Length)) / GsmBlock) : 0;

    public int SampleRate => _intact.SampleRate;

    public int Packets => _intact.Packets;

    public long Samples => _intact.Frames.Count == 0 ? 0 : _intact.Frames[^1].First + _intact.Frames[^1].Samples;

    // The indices of the frames that are failed, in doubt or behind a gap.
    private static IEnumerable<int> Flagged(Run run) => Enumerable.Range(0, run.Frames.Count).Where(i => run.Frames[i].IsFailed || run.Frames[i].FollowsGap);

    private sealed record Frame(long Start, long First, int Samples, IReadOnlyList<ByteRange> Ranges, bool IsFailed, bool FollowsGap, int Packet)
    {
        public Dictionary<string, object>? Before { get; set; }
    }

    // One decode: per channel the samples by position, and per position 0 where nothing is written, 1 where it is and is measured, 2 where the measurements leave it out.
    private sealed class Run : IPcmSink
    {
        public List<Frame> Frames { get; } = [];

        public float[][] Pcm { get; private set; } = [];

        public byte[] Marks { get; private set; } = [];

        public List<(long From, long To)> LeftOut { get; } = [];

        // The blocks placed further out than the arrays hold, with their samples, and after End the number of their samples that are measured.
        private readonly List<(long From, long To, float[][] Pcm)> _far = [];

        // The samples of the block placed at a far position, or null where none is or the measurements leave a part of it out.
        public float[][]? MeasuredFar(long from, int samples) =>
            _far.FirstOrDefault(f => f.From == from && f.To == from + samples && !LeftOut.Any(o => o.From < f.To && o.To > f.From)).Pcm;

        public long FarMeasured { get; private set; }

        public int SampleRate { get; set; }

        // What an integer sample is divided by, so that differences are in LSB of 16 bits whatever the bit depth.
        public float FullScale { get; set; } = 32768;

        public int Packets { get; set; }

        // Where the packet lost or failed starts in the file.
        public long DamagedAt { get; set; }

        // The number of the packet the parser is reading, as the undamaged stream numbers them, and of the first one the damage hits.
        public int Packet { get; set; }

        public int DamagedPacket { get; set; } = int.MaxValue;

        public HashSet<int> LostPackets { get; } = [];

        // The units the decoder could not decode, by their place among those it was handed.
        public List<int> Unreadable { get; } = [];

        public long Length { get; private set; }

        // Every decoding session of the codec is watched: the next one's positions count on from a place of its own, so that both decodes keep them apart.
        public const long Stride = 1L << 20;

        public int Sessions;

        public bool GoesBack;

        public bool StopsGoingBack { get; init; }

        public long Next;

        public sealed class At(Run run, long offset) : IPcmSink
        {
            private long _received;
            private bool _isStopped;

            // As the measurer does (StreamMeasurer): a block that begins before the end of the one before it ends the measuring, so nothing from it on is measured.
            // A file that goes back without damage is compared whole, since a damage that takes the step back away would leave nothing to compare with.
            public void Write(PcmBlock block)
            {
                run.GoesBack |= block.Position < _received;
                _isStopped |= run.StopsGoingBack && block.Position < _received;
                if (_isStopped)
                {
                    return;
                }

                _received = block.Position + block.Length;
                run.WriteAt(block, block.Position + offset);
            }

            public void End(long samples)
            {
            }
        }

        public void Write(PcmBlock block) => WriteAt(block, block.Position);

        private void WriteAt(PcmBlock block, long position)
        {
            // A block number or sample count changed by damage (FLAC, WavPack, ALAC) can place a block further out than the arrays hold. Unless it is withheld, what it holds is compared
            // with the unit it was read from, and counts as uncompared where no unit matches it.
            if (position > 1L << 24)
            {
                var far = new float[block.Channels][];
                for (int c = 0; c < far.Length; c++)
                {
                    far[c] = new float[block.Length];
                    Copy(block, c, far[c]);
                }

                _far.Add((position, position + block.Length, far));
                return;
            }

            int end = checked((int)position + block.Length);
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
                Copy(block, c, Pcm[c].AsSpan((int)position, block.Length));
            }

            Marks.AsSpan((int)position, block.Length).Fill(1);
            Length = Math.Max(Length, end);
        }

        private void Copy(PcmBlock block, int channel, Span<float> target)
        {
            if (block.Format == SampleFormat.Integer)
            {
                ReadOnlySpan<int> integers = block.IntegerChannel(channel);
                for (int i = 0; i < target.Length; i++)
                {
                    target[i] = integers[i] / FullScale;
                }
            }
            else
            {
                block.Floats.Slice(channel * block.Stride, block.Length).CopyTo(target);
            }
        }

        public void End(long samples)
        {
            // The withheld spans can overlap, so their union is taken off: added up they could make the count negative and hide another block's.
            FarMeasured = _far.Sum(far =>
            {
                long measured = far.To - far.From;
                long covered = far.From;
                foreach ((long from, long to) in LeftOut.OrderBy(o => o.From))
                {
                    long start = Math.Max(covered, from);
                    long end = Math.Min(far.To, to);
                    measured -= Math.Max(0, end - start);
                    covered = Math.Max(covered, end);
                }

                return measured;
            });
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

    // MP3+V's noise follows from a sample's position in the stream, which a lost frame moves: here it repeats with every frame.
    private static readonly PlusVDecoder RepeatingNoise = new()
    {
        NoiseSource = (position, into) =>
        {
            for (int b = 0; b < into.Length; b++)
            {
                for (int i = 0; i < into[b].Length; i++)
                {
                    into[b][i] = 0.25 * PlusVKernels.Noise((((position + i) % PlusVSynthesis.FrameSamples) * into.Length) + b);
                }
            }
        },
    };

    private Run Decode(byte[] file, Damage? damage, Steps? steps, bool keepsState = false)
    {
        // The undamaged decode is made first, and never stops.
        var run = new Run { StopsGoingBack = _intact is { GoesBack: false } };
        IDecoder[] decoders = [.. DefaultParsers.Decoders.Select(d => d.Id == _codec ? new Watched(d is PlusVDecoder ? RepeatingNoise : d is Mp3ProDecoder ? new Mp3ProDecoder { ForComparison = true } : d is UsacDecoder ? new UsacDecoder { FillsWithoutSigns = true } : d, run, damage is { Kind: DamageKind.LostUnit } lost ? lost.Hits : [], steps, keepsState) : d)];
        ICodecParser[] codecs = [.. DefaultParsers.Codecs.Select(c => new DamagedPackets(c, run, damage, damage is null ? null : AlsoLost, Flip))];
        var analyzer = new Analyzer(DefaultParsers.Tags, DefaultParsers.Formats, codecs, decoders);
        Report report = analyzer.Analyze(_name, new MemoryStream(file), new AnalysisOptions
        {
            Decoding = new DecodeOptions { Output = stream => stream.CodecId == _codec ? new Run.At(run, run.Next) : null },
        });
        Assert.DoesNotContain(report.Findings, f => f.Code is "parse.failed" or "decode.failed" or "decode.budget-exceeded");
        run.End(run.Length);
        return run;
    }

    public DamageOutcome Apply(Damage damage)
    {
        byte[] file = _file;
        foreach (int unit in Spoiled)
        {
            long[] bytes = BytesOf(unit);
            int at = _file.AsSpan((int)bytes[0], bytes.Length).IndexOf(SpoiledAt);
            Assert.True(at >= 0, "the unit does not hold the bytes to spoil");
            file = [.. file];
            file[bytes[at + 6]] ^= 0x80;
        }

        if (damage.Kind is DamageKind.ZeroedUnit or DamageKind.ZeroedTail or DamageKind.FlippedUnit)
        {
            file = [.. file];
            foreach (int unit in damage.Hits)
            {
                long[] bytes = BytesOf(unit);
                if (damage.Kind is DamageKind.ZeroedUnit or DamageKind.ZeroedTail)
                {
                    Array.ForEach(bytes[(damage.Kind == DamageKind.ZeroedTail ? Into(bytes, damage.Seed) : 0)..], at => file[at] = 0);
                }
                else
                {
                    Flip(file, bytes, damage.Seed);
                }
            }
        }

        if (damage.Kind == DamageKind.ZeroedGsmBlock)
        {
            int samples = GsmBlock == 65 ? 320 : 160;
            file = [.. _file];
            foreach (int unit in damage.Hits)
            {
                Array.Clear(file, (int)_intact.Frames[0].Start + (unit * GsmBlock), GsmBlock);
            }

            Run broken = Decode(file, null, null);
            return Compare(damage, broken, _intact, new Match([.. broken.Frames], (long)damage.Unit * samples, (damage.Unit + 1L) * samples));
        }

        if (damage.Kind == DamageKind.CutEnd)
        {
            long[] bytes = BytesOf(damage.Unit);
            file = _file[..(int)bytes[Into(bytes, damage.Seed)]];
        }

        // By how many bytes a place in the damaged file lies before the same one in the file.
        long moved = 0;
        if (damage.Kind == DamageKind.CutStart)
        {
            long cut = _intact.Frames[damage.Unit].Start + damage.Seed;
            file = [.. Enumerable.Repeat((byte)0x55, JunkBytes), .. _file.AsSpan((int)cut)];
            moved = cut - JunkBytes;
        }

        Run damaged = Decode(file, damage, null, keepsState: true);
        Match match = Matched(damage, damaged, moved);
        // What the undamaged file's frames are already in doubt for reveals nothing about the damage.
        // A file that ends inside a unit shows that by itself.
        bool isRevealed = damage.Kind == DamageKind.CutEnd || Reveals(damaged);
        DamageOutcome plain = Compare(damage, damaged, _intact, match) with { IsRevealed = isRevealed };
        Run[] unseen = isRevealed && damage.Kind == DamageKind.FlippedUnit && plain.Largest > _bound ? Unseen(damage, file) : [];
        plain = unseen.Length > 0 ? Compare(damage, damaged, _intact, match, unseen) with { IsRevealed = true } : plain;
        plain = plain with { Unchecked = Unchecked(damage, damaged, match) };
        if (plain.Need == 0 || !isRevealed)
        {
            return plain;
        }

        // The undamaged decode again, with the generators at each unit where the damaged one's are. After a gap that is the state before the unit or, where the decoder starts over, its first.
        DamageOutcome best = plain;
        foreach (bool startsOver in damaged.Frames.Exists(f => f.FollowsGap) ? new[] { true, false } : [false])
        {
            var before = new Dictionary<long, Dictionary<string, object>>();
            for (int i = 0; i < match.Units.Length; i++)
            {
                if (match.Units[i] is { Before.Count: > 0 } f && _intact.Frames[i].First >= match.End)
                {
                    before[_intact.Frames[i].First] = f.FollowsGap && startsOver ? damaged.Frames.First(x => x.Before is not null).Before! : f.Before!;
                }
            }

            if (before.Count == 0)
            {
                break;
            }

            DamageOutcome inStep = Compare(damage, damaged, Decode(_file, null, new Steps(before)), match, unseen);
            best = inStep.Largest < best.Largest || (inStep.Largest == best.Largest && inStep.Need < best.Need) ? inStep : best;
        }

        return plain with { LargestInStep = best.Largest, Need = best.Need, LastPast = best.LastPast };
    }

    // The codecs whose units end in their check.
    private static readonly HashSet<string> EndChecked = ["flac", "mlp", "tak", "truehd", "tta"];

    private long Unchecked(Damage damage, Run damaged, Match match)
    {
        if (_bound != 0)
        {
            return 0;
        }

        IEnumerable<Frame> units = damaged.Unreadable.Select(i => damaged.Frames[i]);
        if (damage.Kind == DamageKind.CutEnd && EndChecked.Contains(_codec) && match.Units[damage.Unit] is { } cut)
        {
            units = units.Append(cut);
        }

        return units.Distinct().Sum(f => damaged.Marks.Skip((int)f.First).Take(f.Samples).LongCount(m => m == 1));
    }

    private long[] BytesOf(int unit) => [.. _intact.Frames[unit].Ranges.SelectMany(r => Enumerable.Range(0, (int)r.Length).Select(i => r.Offset + i))];

    // A place inside the unit, neither its first byte nor past its last; for every fourth seed its last byte, which is where a unit's checksum often is.
    private static int Into(long[] bytes, int seed) => bytes.Length < 2 ? 0 : seed % 4 == 0 ? bytes.Length - 1 : 1 + new Random(seed).Next(bytes.Length - 1);

    // A lossless decoder's checksums over decoded audio (Monkey's Audio, WavPack, mp3HD) flag no frame in the parser: what shows such a damage is what the decoder leaves out.
    // A unit the decoder cannot decode is shown by its finding.
    private bool Reveals(Run damaged) => damaged.Frames.Count != _intact.Frames.Count || !Flagged(damaged).SequenceEqual(Flagged(_intact))
        || !damaged.Unreadable.SequenceEqual(_intact.Unreadable) || (_bound == 0 && !damaged.LeftOut.SequenceEqual(_intact.LeftOut));

    // The decodes with only some of the flipped bits, of those sets that nothing shows (a bit in data no check covers, or two that cancel in a check's sum): what they give by
    // themselves is damage nothing reveals, whatever the other bits show. The flips are at most a few, so every set is tried.
    private Run[] Unseen(Damage damage, byte[] file)
    {
        (int At, int Bit)[] flipped = [.. Enumerable.Range(0, file.Length).Where(at => file[at] != _file[at])
            .SelectMany(at => Enumerable.Range(0, 8).Where(bit => ((file[at] ^ _file[at]) >> bit & 1) != 0).Select(bit => (at, bit)))];
        var unseen = new List<Run>();
        for (int set = 1; flipped.Length <= 8 && set < (1 << flipped.Length) - 1; set++)
        {
            byte[] some = [.. _file];
            for (int i = 0; i < flipped.Length; i++)
            {
                some[flipped[i].At] ^= (byte)((set >> i & 1) << flipped[i].Bit);
            }

            Run run = Decode(some, damage, null);
            if (!Reveals(run))
            {
                unseen.Add(run);
            }
        }

        return [.. unseen];
    }

    // Between one and four flipped bits, half of the time among the first 40 bytes, where the headers and the side information are.
    private void Flip(byte[] data, long[] at, int seed)
    {
        if (Bits is not null)
        {
            foreach (long bit in Bits)
            {
                data[at[bit / 8]] ^= (byte)(0x80 >> (int)(bit % 8));
            }

            return;
        }

        var random = new Random(seed);
        int reach = random.Next(2) == 0 ? Math.Min(at.Length, 40) : at.Length;
        for (int flips = 1 + random.Next(4); flips > 0 && reach > 0; flips--)
        {
            data[at[random.Next(reach)]] ^= (byte)(1 << random.Next(8));
        }
    }

    // Units: for each unit of the undamaged stream the one of the damaged stream that comes of the same bytes, null where it has none. The damaged unit reaches from From to End.
    private sealed record Match(Frame?[] Units, long From, long End);

    private const int JunkBytes = 64;

    private Match Matched(Damage damage, Run damaged, long moved = 0)
    {
        // Several units can start in one packet, whose place stands for theirs: a damaged packet takes the first ones of the packet after it and the last ones of the one before.
        long at = damage.Kind is DamageKind.LostPacket or DamageKind.FailedPacket ? damaged.DamagedAt : _intact.Frames[damage.Unit].Start;
        // A frame placed before the stream's first one has no place of its own (the parser names the container's node): it is found by its position and length instead.
        bool IsPlaced(Frame f) => f.Start >= _intact.Frames[0].Start;
        static long Bytes(Frame f) => f.Ranges.Sum(r => r.Length);
        Dictionary<long, Frame[]> theirs = damaged.Frames.Where(f => f.Start + moved >= _intact.Frames[0].Start).GroupBy(f => f.Start + moved).ToDictionary(g => g.Key, g => g.ToArray());
        var units = new List<Frame?>();
        bool isPlaceless = _intact.Frames.TrueForAll(f => f.Start == _intact.Frames[0].Start);
        if (isPlaceless)
        {
            // WMA Voice's superframes name no place of their own: each is known by the packet it was read in and its number among that packet's. A superframe a damage takes from a
            // packet's superframes is its first, which the packet before began, so from the first packet hit on they are numbered from the end.
            Dictionary<int, Frame[]> byPacket = damaged.Frames.GroupBy(f => f.Packet).ToDictionary(g => g.Key, g => g.ToArray());
            foreach (IGrouping<int, Frame> ours in _intact.Frames.GroupBy(f => f.Packet))
            {
                Frame[] others = byPacket.GetValueOrDefault(ours.Key) ?? [];
                // Where the packet itself is lost, what is still numbered as its own is what the parser held to the end, its first superframe.
                int behind = ours.Key < damaged.DamagedPacket || damaged.LostPackets.Contains(ours.Key) ? 0 : ours.Count() - others.Length;
                units.AddRange(ours.Select((_, i) => i - behind >= 0 && i - behind < others.Length ? others[i - behind] : null));
            }
        }

        foreach (IGrouping<long, Frame> ours in _intact.Frames.Where(_ => !isPlaceless).GroupBy(f => f.Start))
        {
            Frame[] others = theirs.GetValueOrDefault(ours.Key) ?? [];
            int skipped = ours.Key > at ? ours.Count() - others.Length : 0;
            units.AddRange(ours.Select((_, i) => i - skipped >= 0 && i - skipped < others.Length ? others[i - skipped] : null));
        }

        if (!isPlaceless)
        {
            var used = units.OfType<Frame>().ToHashSet(ReferenceEqualityComparer.Instance);
            for (int i = 0; i < units.Count; i++)
            {
                Frame ours = _intact.Frames[i];
                units[i] ??= damaged.Frames.Find(f => (!IsPlaced(f) || !IsPlaced(ours)) && f.First == ours.First && f.Samples == ours.Samples && Bytes(f) == Bytes(ours) && !used.Contains(f));
            }
        }

        int first = damage.Unit;
        int last = damage.Unit;
        if (damage.Kind is DamageKind.LostPacket or DamageKind.FailedPacket)
        {
            first = units.FindIndex(u => u is null or { IsFailed: true });
            first = first < 0 ? units.Count - 1 : first;
            last = first;
            while (last + 1 < units.Count && units[last + 1] is null or { IsFailed: true })
            {
                last++;
            }
        }
        else if (damage.Kind == DamageKind.CutStart)
        {
            // Everything before the first unit the cut file holds whole is what is damaged.
            last = units.FindIndex(u => u is not null) - 1;
            Assert.InRange(last, 0, units.Count - 2);
            return new Match([.. units], _intact.Frames[0].First, _intact.Frames[last].First + _intact.Frames[last].Samples);
        }
        else if (damage.Kind is DamageKind.LostUnit or DamageKind.ZeroedUnit)
        {
            foreach (int unit in damage.Hits)
            {
                units[unit] = null;
            }
        }

        return new Match([.. units], _intact.Frames[first].First, _intact.Frames[last].First + _intact.Frames[last].Samples);
    }

    private DamageOutcome Compare(Damage damage, Run damaged, Run intact, Match match, Run[]? unseen = null)
    {
        double largest = 0;
        long past = match.End;
        long need = match.End;
        long leftOut = 0;
        var isCompared = new bool[damaged.Length];
        int channels = Math.Min(damaged.Pcm.Length, intact.Pcm.Length);

        double From(Run reference, long at, long i)
        {
            double apart = 0;
            for (int c = 0; c < channels; c++)
            {
                apart = Math.Max(apart, Math.Abs(damaged.Pcm[c][at] - (double)reference.Pcm[c][i]));
            }

            return apart * 32768.0;
        }

        // From the undamaged decode, or from that with unseen bits alone where it is nearer.
        double Apart(long at, long i) => (unseen ?? []).Where(r => i < r.Length).Select(r => From(r, at, i)).Append(From(intact, at, i)).Min();

        // By how much the positions of the damaged decode are behind, as the matched unit before the one compared has it.
        long behind = 0;
        for (int u = 0; u < match.Units.Length; u++)
        {
            Frame unit = intact.Frames[u];
            Frame? other = match.Units[u];
            bool isDamaged = (unit.First >= match.From && unit.First < match.End) || (damage.Second > 0 && u == damage.Second && damage.Kind is not (DamageKind.LostPacket or DamageKind.FailedPacket));
            long end = Math.Min(unit.First + unit.Samples, intact.Length);
            double most = 0;
            int written = 0;
            int measured = 0;
            for (long i = unit.First; i < end; i++)
            {
                if (intact.Marks[i] == 0)
                {
                    continue;
                }

                // A unit read with another length after a damaged one (a Vorbis packet after another block size) ends where it did.
                long at = other is null ? -1 : i - unit.First - unit.Samples + other.First + other.Samples;
                byte mark = at < (other?.First ?? 0) || at >= damaged.Length ? (byte)0 : damaged.Marks[at];
                leftOut += mark != 1 && intact.Marks[i] == 1 && (i < match.From || i >= match.End) ? 1 : 0;
                if (mark == 0)
                {
                    continue;
                }

                isCompared[at] = true;
                double apart = Apart(at, i);

                // Right after a gap a decoder may first write what is left of the audio before it, at the positions that follow. A gap before this one has moved those.
                if (apart > _bound && other!.FollowsGap && at + behind >= 0 && at + behind < intact.Length)
                {
                    apart = Math.Min(apart, Apart(at, at + behind));
                }

                most = Math.Max(most, apart);
                written++;
                measured += mark == 1 ? 1 : 0;
                need = apart > _bound ? Math.Max(need, i + 1) : need;
                // Flipped bits that nothing shows are the unit's own; what they do to the units after it counts.
                if (mark == 1 && !(isDamaged && damage.Kind == DamageKind.FlippedUnit))
                {
                    past = apart > _bound ? Math.Max(past, i + 1) : past;
                    largest = Math.Max(largest, apart);
                }
            }

            behind = other is null ? behind : unit.First + unit.Samples - other.First - other.Samples;
            Trace?.Invoke(FormattableString.Invariant($"{u} at {unit.First}+{unit.Samples} (file {unit.Start}) from {other?.First}{(isDamaged ? " damaged" : "")}{(other?.FollowsGap == true ? " after a gap" : "")}: {most:F2} LSB, {measured} of {written} measured"));
        }

        // What the damaged decode measures and no unit above covers is compared by position, shifted as the matched unit before it is, so that no measured sample goes unchecked;
        // what has no such position is counted.
        var shifts = new SortedList<long, long>();
        for (int u = 0; u < match.Units.Length; u++)
        {
            if (match.Units[u] is { } other)
            {
                shifts[other.First] = other.First + other.Samples - intact.Frames[u].First - intact.Frames[u].Samples;
            }
        }

        long uncompared = damaged.FarMeasured;
        long shift = 0;
        int next = 0;
        for (long at = 0; at < damaged.Length; at++)
        {
            while (next < shifts.Count && shifts.Keys[next] <= at)
            {
                shift = shifts.Values[next++];
            }

            if (damaged.Marks[at] != 1 || isCompared[at])
            {
                continue;
            }

            long i = at - shift;
            if (i < 0 || i >= intact.Length || intact.Marks[i] == 0)
            {
                uncompared++;
                continue;
            }

            double apart = Apart(at, i);
            need = apart > _bound ? Math.Max(need, i + 1) : need;
            past = apart > _bound ? Math.Max(past, i + 1) : past;
            largest = Math.Max(largest, apart);
        }

        // A unit placed past what the arrays hold has no position to compare by: its samples are compared with those of the unit it was read from.
        for (int u = 0; u < match.Units.Length; u++)
        {
            Frame unit = intact.Frames[u];
            if (match.Units[u] is not { } other || unit.First + unit.Samples > intact.Length || damaged.MeasuredFar(other.First, unit.Samples) is not { } pcm)
            {
                continue;
            }

            uncompared -= unit.Samples;
            for (int c = 0; c < Math.Min(pcm.Length, intact.Pcm.Length); c++)
            {
                for (int i = 0; i < unit.Samples; i++)
                {
                    largest = Math.Max(largest, Math.Abs(pcm[c][i] - (double)intact.Pcm[c][unit.First + i]) * 32768.0);
                }
            }
        }

        return new DamageOutcome(damage, true, largest, largest, past - match.End, need - match.End, leftOut, uncompared);
    }

    // Hands the packets of the damaged stream on without the one lost, or with the bits of the one that fails flipped.
    private sealed class DamagedPackets(ICodecParser real, Run run, Damage? damage, int? alsoLost, Action<byte[], long[], int> flip) : ICodecParser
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
                if (index == alsoLost || (damage is { Kind: DamageKind.LostPacket } d && d.Hits.Contains(index)))
                {
                    isLost = true;
                    run.LostPackets.Add(index);
                    run.DamagedPacket = Math.Min(run.DamagedPacket, index);
                    run.DamagedAt = run.DamagedAt == 0 ? packet.FileStart : run.DamagedAt;
                }
                else if (damage is { Kind: DamageKind.FailedPacket } f && f.Hits.Contains(index))
                {
                    run.DamagedPacket = Math.Min(run.DamagedPacket, index);
                    run.DamagedAt = run.DamagedAt == 0 ? packet.FileStart : run.DamagedAt;
                    run.Packet = index;
                    byte[] data = packet.Data.ToArray();
                    flip(data, [.. Enumerable.Range(0, data.Length).Select(i => (long)i)], f.Seed);
                    yield return Copy(packet, data, followsGap: isLost || packet.FollowsGap, fails: true);
                    isLost = false;
                }
                else
                {
                    run.Packet = index;
                    yield return isLost ? Copy(packet, packet.Data, followsGap: true, packet.FailsChecksum) : packet;
                    isLost = false;
                }
            }

            // What the parser still holds is read after the last packet, as the packet that follows it would have read it first.
            run.Packet++;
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
    private sealed class Watched(IDecoder real, Run run, int[] lost, Steps? steps, bool keepsState) : IDecoder
    {
        public string Id => real.Id;

        public long WorkPerInputByte => real.WorkPerInputByte;

        public bool DeclaresChecksums => real.DeclaresChecksums;

        public IFrameDecoder Open(DecodeContext context)
        {
            long offset = run.Sessions++ * Run.Stride;
            Frames? frames = null;
            frames = new Frames(real.Open(new DecodeContext(context.Setup, context.CancellationToken, context.AddFinding, format =>
            {
                run.SampleRate = run.SampleRate == 0 ? format.SampleRate : run.SampleRate;
                run.FullScale = 1L << (format.BitsPerSample - 1);
                run.Next = offset;
                return context.DeclareOutput(format);
            }, units =>
            {
                frames?.AtWork();
                context.AddWork(units);
            }, () => context.LentBuffers, context.Withhold, (position, samples, reason) =>
            {
                run.LeftOut.Add((position + offset, position + samples + offset));
                context.WithholdFromMeasurements(position, samples, reason);
            }, context.BreakMeasurements)), run, lost, steps, keepsState, offset);
            return frames;
        }

        private sealed class Frames(IFrameDecoder decoder, Run run, int[] lost, Steps? steps, bool keepsState, long offset) : IFrameDecoder
        {
            private bool _isAfterLoss;
            private bool _isWaiting;

            // The first charge of a unit comes when most decoders have started over, and before they draw noise.
            public void AtWork()
            {
                if (!_isWaiting)
                {
                    return;
                }

                _isWaiting = false;
                Frame frame = run.Frames[^1];
                if (steps is not null && steps.Before.TryGetValue(frame.First, out Dictionary<string, object>? before))
                {
                    Generators.Set(decoder, before);
                }

                frame.Before = keepsState ? Generators.Get(decoder) : null;
            }

            public int Decode(in CodedFrame frame)
            {
                CodedFrame handed = _isAfterLoss ? frame with { FollowsGap = true } : frame;
                _isAfterLoss = lost.Contains(run.Frames.Count);
                run.Frames.Add(new Frame(frame.Bytes.FileStart, frame.FirstSample + offset, frame.Samples, frame.Bytes.FileRanges(), frame.Doubt is not null, handed.FollowsGap, run.Packet));
                _isWaiting = !_isAfterLoss;
                if (_isAfterLoss)
                {
                    return 0;
                }

                // The host leaves out a unit that fails its checksum or is in doubt itself.
                if (frame.Doubt is not null)
                {
                    run.LeftOut.Add((frame.FirstSample + offset, frame.FirstSample + offset + frame.Samples));
                }

                try
                {
                    return decoder.Decode(handed);
                }
                catch (Exception e) when (e is InvalidDataException or EndOfStreamException)
                {
                    run.Unreadable.Add(run.Frames.Count - 1);
                    throw;
                }
            }

            // Where the unit lost is the last one, no unit after it follows a gap: the decoder is told at the end, as a parser tells it.
            public IReadOnlyList<ChecksumResult> Finish(DecodeEnd end) => decoder.Finish(lost.Contains(run.Frames.Count - 1) ? end with { EndsAtLoss = true } : end);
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
                foreach (object? item in at is IDictionary map ? map.Values : items)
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

        // The decoders' own classes, and arrays, lists and dictionaries of them.
        private static bool IsWalked(Type type) =>
            type.IsArray ? IsWalked(type.GetElementType()!)
            : type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(List<>) || type.GetGenericTypeDefinition() == typeof(Dictionary<,>)) ? IsWalked(type.GetGenericArguments()[^1])
            : (type.IsClass || type.IsInterface) && type.Namespace?.Contains(".Decoding", StringComparison.Ordinal) == true;
    }
}
