// The matrix: which encodes are made. A job is one file: a codec, an input format, a signal and the properties set before the encode, one setting at a time from the defaults
// (docs/development.md, "WMA encoder properties"). The codec's own base properties come first and are recorded as base; a job that sets a base key replaces it.
namespace WmaEncoderMatrix;

public sealed record Fmt(int Channels, int Rate, int Bits)
{
    public string Name => $"{Channels}ch-{Rate}-{Bits}";
}

public sealed record PropSet(string Name, object Value, bool Base = false);

public sealed record Job(string Id, char Codec, Fmt Format, string Signal, List<PropSet> Props, string Route, bool Probe = false)
{
    public string File => $"{CodecName}-{Format.Name}-{Signal}-{Id}.wma";
    public string CodecName => Codec switch { 'S' => "std", 'P' => "pro", _ => "lossless" };
    public int FormatTag => Codec switch { 'S' => 0x161, 'P' => 0x162, _ => 0x163 };
}

public static class Plan
{
    public static readonly string[] Signals = { "tones", "noise", "clicks", "speech" };
    public static double Seconds = 3;
    // The declared average bit rate to put on the output type before AddStream (0 leaves the encoder's own); for asking whether the Sink Writer's ASF sink then keeps every media object.
    public static uint AvgBitrate;

    private static readonly Fmt Cd = new(2, 44100, 16);

    public static IEnumerable<Fmt> LosslessAccepted => new[]
    {
        new Fmt(2, 44100, 16), new Fmt(2, 44100, 24), new Fmt(2, 48000, 24), new Fmt(2, 88200, 24), new Fmt(2, 96000, 24),
        new Fmt(6, 48000, 24), new Fmt(6, 88200, 24), new Fmt(6, 96000, 24),
    };

    // Formats the earlier Format SDK sweep got no answer for; asked once each so the refusal is on record.
    public static IEnumerable<Fmt> LosslessProbes => new[]
    {
        new Fmt(1, 44100, 16), new Fmt(2, 48000, 16), new Fmt(2, 22050, 16), new Fmt(6, 44100, 24), new Fmt(6, 48000, 16), new Fmt(8, 48000, 24), new Fmt(1, 48000, 24), new Fmt(2, 192000, 24),
    };

    public static List<PropSet> BaseProps(char codec) => codec == 'L'
        ? new List<PropSet> { new("VBRENABLED", true, true), new("CONSTRAIN_ENUMERATED_VBRQUALITY", true, true), new("DESIRED_VBRQUALITY", 100u, true) }
        : new List<PropSet>();

    // The target of the picker: bytes per second of the CBR type to take (Standard, Professional), the quality of the VBR type otherwise.
    public static int TargetBytesPerSecond(char codec, Fmt f) => codec == 'S' ? 16000 : f.Channels > 2 ? 48000 : 24000;

    public static IEnumerable<Job> Build(char codec, string plan)
    {
        var jobs = new List<Job>();
        string[] sigs = { "tones", "noise" };

        void Add(string id, Fmt f, string signal, string route, params (string, object)[] props)
        {
            var list = BaseProps(codec);
            var set = new HashSet<string>(props.Select(p => p.Item1));
            list.RemoveAll(p => set.Contains(p.Name));
            list.AddRange(props.Select(p => new PropSet(p.Item1, p.Item2)));
            jobs.Add(new Job(id, codec, f, signal, list, route));
        }

        if (plan == "music")
        {
            // Real music through Lossless at three complexities, with the encoder's default (complexity 0) beside them; the WAVs come from the FLAC masters, not from wma_signals.py.
            if (codec == 'L')
            {
                foreach (var (sig, fmt) in new[] { ("sintel51", new Fmt(6, 48000, 24)), ("sintelst", new Fmt(2, 48000, 24)) })
                {
                    Add("default", fmt, sig, "config");
                    foreach (uint c in new uint[] { 50, 75, 100 })
                    {
                        Add($"complexity{c}", fmt, sig, "config", ("CONSTRAINENCCOMPLEXITY", true), ("ENCCOMPLEXITY", c));
                    }
                }
            }

            return jobs;
        }

        if (plan == "fixtures")
        {
            // The files the project commits (docs/development.md, "WMA encoder properties"): two seconds, one setting each, the signals of the other Windows fixtures (quiet for Lossless).
            var cx = new Fmt(2, 44100, 16);
            switch (codec)
            {
                case 'L':
                    Add("complexity100", cx, "quiet", "config", ("CONSTRAINENCCOMPLEXITY", true), ("ENCCOMPLEXITY", 100u));
                    Add("complexity50", cx, "quiet", "config", ("CONSTRAINENCCOMPLEXITY", true), ("ENCCOMPLEXITY", 50u));
                    Add("latency-enc100", cx, "quiet", "config", ("CONSTRAINENCLATENCY", true), ("MAXENCLATENCYMS", 100u));
                    Add("latency-dec50", cx, "quiet", "config", ("CONSTRAINDECLATENCY", true), ("MAXDECLATENCYMS", 50u));
                    Add("no-drc", cx, "quiet", "config", ("WMAENC_GENERATE_DRC_PARAMS", false));
                    Add("complexity100", new Fmt(6, 48000, 24), "quiet", "config", ("CONSTRAINENCCOMPLEXITY", true), ("ENCCOMPLEXITY", 100u));
                    break;
                case 'S':
                    Add("bufferless", cx, "tones", "config", ("WMAENC_BUFFERLESSCBR", true));
                    Add("complexity0", cx, "tones", "config", ("CONSTRAINENCCOMPLEXITY", true), ("ENCCOMPLEXITY", 0u));
                    Add("complexity50", cx, "tones", "config", ("CONSTRAINENCCOMPLEXITY", true), ("ENCCOMPLEXITY", 50u));
                    break;
                default:
                    Add("complexity0", cx, "tones", "config", ("CONSTRAINENCCOMPLEXITY", true), ("ENCCOMPLEXITY", 0u));
                    Add("complexity50", cx, "tones", "config", ("CONSTRAINENCCOMPLEXITY", true), ("ENCCOMPLEXITY", 50u));
                    foreach (uint size in new uint[] { 512, 1024, 4096 })
                    {
                        Add($"framesize{size}", cx, "tones", "config", ("REQUESTING_A_FRAMESIZE", true), ("PREFERRED_FRAMESIZE", size));
                    }

                    Add("no-drc", cx, "tones", "config", ("WMAENC_GENERATE_DRC_PARAMS", false));
                    Add("rtspdif", cx, "tones", "config", ("WMAENC_RTSPDIF", true));
                    break;
            }

            return jobs;
        }

        if (plan == "smoke")
        {
            Add("base", Cd, "tones", "config");
            Add("cx50", Cd, "tones", "config", ("CONSTRAINENCCOMPLEXITY", true), ("ENCCOMPLEXITY", 50u));
            Add("cx50svc", Cd, "tones", "service", ("CONSTRAINENCCOMPLEXITY", true), ("ENCCOMPLEXITY", 50u));
            Add("noisesub0", Cd, "tones", "config", ("DYN_ALLOW_NOISESUB", false));
            return jobs;
        }

        Fmt[] primary = codec switch
        {
            'S' => new[] { Cd, new Fmt(2, 48000, 16) },
            'P' => new[] { Cd, new Fmt(6, 48000, 16) },
            _ => new[] { Cd, new Fmt(2, 96000, 24) },
        };

        // Base encodes: every format and signal.
        IEnumerable<Fmt> baseFormats = codec switch
        {
            'L' => LosslessAccepted,
            'S' => new[] { Cd, new Fmt(2, 48000, 16), new Fmt(1, 22050, 16), new Fmt(1, 44100, 16) },
            _ => new[] { Cd, new Fmt(6, 48000, 16), new Fmt(2, 48000, 24), new Fmt(2, 96000, 24), new Fmt(1, 44100, 16) },
        };
        foreach (var f in baseFormats)
        {
            foreach (var s in Signals)
            {
                Add("base", f, s, "config");
            }
        }

        if (codec == 'L')
        {
            foreach (var f in LosslessProbes)
            {
                jobs.Add(new Job("base", codec, f, "tones", BaseProps(codec), "config", Probe: true));
            }
        }

        // Complexity: constrained at 0, 25, 50, 75 and 100, in every format of the codec, by both routes in the first format.
        foreach (var f in baseFormats)
        {
            foreach (var s in codec == 'L' ? new[] { "tones", "noise", "speech" } : new[] { "tones", "noise" })
            {
                foreach (uint c in new uint[] { 0, 25, 50, 75, 100 })
                {
                    Add($"cx{c}", f, s, "config", ("CONSTRAINENCCOMPLEXITY", true), ("ENCCOMPLEXITY", c));
                }
            }
        }

        foreach (var s in sigs)
        {
            foreach (uint c in new uint[] { 0, 50, 100 })
            {
                Add($"cx{c}svc", Cd, s, "service", ("CONSTRAINENCCOMPLEXITY", true), ("ENCCOMPLEXITY", c));
            }
        }

        // Single properties, in two formats and two signals each.
        var single = new List<(string Id, (string, object)[] Props)>();

        void Prop(string id, params (string, object)[] props)
        {
            single.Add((id, props));
        }

        foreach (var p in Props.All.Where(p => p.Type == Vt.Bool && p.Access.Contains('w') && p.AppliesTo(codec)))
        {
            if (p.Name is "ENDOFPASS" or "VBRENABLED" or "REQUESTING_A_FRAMESIZE" or "AVGCONSTRAINED" or "PEAKCONSTRAINED" or "CONSTRAINENCCOMPLEXITY" or "CONSTRAINDECLATENCY" or "CONSTRAINENCLATENCY"
                or "CONSTRAIN_ENUMERATED_VBRQUALITY")
            {
                continue;
            }

            Prop(p.Name + "-off", (p.Name, false));
            Prop(p.Name + "-on", (p.Name, true));
        }

        Prop("CHECKDATACONSISTENCY2P-off", ("CHECKDATACONSISTENCY2P", false));
        Prop("CHECKDATACONSISTENCY2P-on", ("CHECKDATACONSISTENCY2P", true));
        Prop("VBRENABLED-off", ("VBRENABLED", false));
        Prop("VBRENABLED-on", ("VBRENABLED", true));
        Prop("CONSTRAINENCCOMPLEXITY-on", ("CONSTRAINENCCOMPLEXITY", true));
        Prop("ENCCOMPLEXITY0-unconstrained", ("ENCCOMPLEXITY", 0u));
        Prop("ENCCOMPLEXITY100-unconstrained", ("ENCCOMPLEXITY", 100u));
        foreach (uint q in new uint[] { 0, 10, 25, 50, 75, 90, 98, 100 })
        {
            Prop($"vbrq{q}", ("VBRENABLED", true), ("CONSTRAIN_ENUMERATED_VBRQUALITY", true), ("DESIRED_VBRQUALITY", q));
            Prop($"vbrq{q}-unconstrained", ("VBRENABLED", true), ("DESIRED_VBRQUALITY", q));
        }

        foreach (uint e in new uint[] { 0, 1, 2 })
        {
            Prop($"ENHANCED_WMA-{e}", ("ENHANCED_WMA", e));
        }

        foreach (int n in new[] { 1, 2 })
        {
            Prop($"PASSESUSED-{n}", ("PASSESUSED", n));
        }

        Prop("CONSTRAINENCLATENCY-alone", ("CONSTRAINENCLATENCY", true));
        Prop("CONSTRAINDECLATENCY-alone", ("CONSTRAINDECLATENCY", true));
        foreach (uint ms in new uint[] { 50, 100, 500, 2000, 5000 })
        {
            Prop($"enclat{ms}", ("CONSTRAINENCLATENCY", true), ("MAXENCLATENCYMS", ms));
        }

        foreach (uint ms in new uint[] { 50, 100, 500, 1500, 5000 })
        {
            Prop($"declat{ms}", ("CONSTRAINDECLATENCY", true), ("MAXDECLATENCYMS", ms));
        }

        foreach (var key in new[] { "DYN_BANDTRUNC_BWCEIL", "DYN_BANDTRUNC_BWFLOOR", "DYN_BANDTRUNC_QCEIL", "DYN_BANDTRUNC_QFLOOR" })
        {
            foreach (float v in new[] { 0f, 0.5f, 1f, 8000f, 16000f })
            {
                Prop($"{key}-{v:0.##}", ("DYN_BANDTRUNCATION", true), (key, v));
            }
        }

        var avgPairs = codec == 'L' ? new[] { (3000, 500000), (3000, 1000000) } : new[] { (1000, 64000), (3000, 128000), (10000, 192000) };
        foreach (var (bavg, ravg) in avgPairs)
        {
            Prop($"avg-{bavg}-{ravg}", ("VBRENABLED", true), ("AVGCONSTRAINED", true), ("DYN_VBR_BAVG", bavg), ("DYN_VBR_RAVG", ravg));
        }

        Prop("AVGCONSTRAINED-alone", ("AVGCONSTRAINED", true));
        if (codec != 'L')
        {
            Prop("PEAKCONSTRAINED-alone", ("PEAKCONSTRAINED", true));
            foreach (var (rmax, bmax) in new[] { (192000, 1000), (256000, 3000), (384000, 5000) })
            {
                Prop($"peak-{rmax}-{bmax}", ("PEAKCONSTRAINED", true), ("RMAX", rmax), ("BMAX", bmax));
            }

            Prop("ORIGWAVEFORMAT", ("WMAENC_ORIGWAVEFORMAT", "input-format"));
        }

        if (codec == 'P')
        {
            Prop("REQUESTING_A_FRAMESIZE-on-alone", ("REQUESTING_A_FRAMESIZE", true));
            Prop("REQUESTING_A_FRAMESIZE-off", ("REQUESTING_A_FRAMESIZE", false));
            foreach (uint size in new uint[] { 512, 1024, 2048, 4096, 8192, 16384 })
            {
                Prop($"framesize{size}", ("REQUESTING_A_FRAMESIZE", true), ("PREFERRED_FRAMESIZE", size));
            }
        }

        foreach (var f in primary)
        {
            foreach (var s in sigs)
            {
                foreach (var (id, props) in single)
                {
                    Add(id, f, s, "config", props);
                }
            }
        }

        return jobs;
    }

    public static IEnumerable<(string Kind, Fmt Format)> SignalFiles(string plan, string codecs)
    {
        var set = new HashSet<(string, Fmt)>();
        foreach (char codec in codecs)
        {
            foreach (var j in Build(codec, plan))
            {
                set.Add((j.Signal, j.Format));
            }
        }

        return set.OrderBy(x => x.Item2.Name).ThenBy(x => x.Item1);
    }
}
