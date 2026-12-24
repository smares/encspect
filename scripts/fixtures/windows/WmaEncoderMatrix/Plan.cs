// The matrix: which encodes are made. A job is one file: a codec, an input format, a signal and the properties set before the encode, one setting at a time from the defaults
// (docs/development.md, "WMA encoder properties"). The codec's own base properties come first and are recorded as base; a job that sets a base key replaces it.
namespace WmaEncoderMatrix;

public sealed record Fmt(int Channels, int Rate, int Bits)
{
    public string Name => $"{Channels}ch-{Rate}-{Bits}";
}

public delegate void AddJob(string id, Fmt format, string signal, string route, params (string, object)[] props);

public sealed record PropSet(string Name, object Value, bool Base = false);

public sealed record Job(string Id, char Codec, Fmt Format, string Signal, List<PropSet> Props, string Route, bool Probe = false)
{
    // Bytes per second of the CBR type to take, where the job asks for one (the plan lowrate); the plan's own target otherwise.
    public int? TargetBytes { get; init; }

    public string File => $"{CodecName}-{Format.Name}-{Signal}-{Id}.wma";
    public string CodecName => Codec switch { 'S' => "std", 'P' => "pro", _ => "lossless" };
    public int FormatTag => Codec switch { 'S' => 0x161, 'P' => 0x162, _ => 0x163 };
}

public static class Plan
{
    public static readonly string[] Signals = { "tones", "noise", "clicks", "speech" };
    public static double Seconds = 3;

    // The folder of WAVs the plan "wma32k" takes its signals from: every file of 2 channels, 32 kHz and 16 bits (wma_pro_32k_signals.py).
    public static string SignalFolder = "signals";

    // "none", "cbr" or "quality": the video stream beside the audio.
    public static string Video = "none";
    // The declared average bit rate to put on the output type before AddStream (0 leaves the encoder's own); for asking whether the Sink Writer's ASF sink then keeps every media object.
    public static uint AvgBitrate;

    private static readonly Fmt Cd = new(2, 44100, 16);

    public static readonly string[] TargetedTypes = { "intnoise", "int2noise", "arnoise", "lftone", "lfstack", "dc", "ramp", "switch" };
    public static readonly string[] TargetedVariants = { "mid-indep", "full-same", "full-anti", "quiet-corr" };

    public static IEnumerable<string> TargetedSignals => TargetedTypes.SelectMany(t => TargetedVariants.Select(v => $"{t}-{v}"));

    // Formats the encoder has no mode for, as the earlier sweeps found; asked again with the targeted signals' two kinds, so that a mode that only some rates offer would show.
    private static IEnumerable<Fmt> TargetedProbes => new[]
    {
        new Fmt(1, 8000, 16), new Fmt(1, 11025, 16), new Fmt(1, 22050, 16), new Fmt(1, 44100, 16), new Fmt(1, 48000, 24), new Fmt(1, 96000, 24),
        new Fmt(2, 8000, 16), new Fmt(2, 11025, 16), new Fmt(2, 22050, 16), new Fmt(2, 48000, 16), new Fmt(2, 176400, 24), new Fmt(2, 192000, 24),
        new Fmt(6, 44100, 24), new Fmt(6, 48000, 16), new Fmt(6, 176400, 24), new Fmt(6, 192000, 24), new Fmt(8, 48000, 24),
    };

    private static void BuildTargeted(string part, AddJob add, List<Job> jobs)
    {
        Seconds = 2;
        var stereo = new Fmt(2, 44100, 16);
        var high = new Fmt(2, 96000, 24);
        var surround = new Fmt(6, 48000, 24);
        switch (part)
        {
            case "base":
                foreach (var f in LosslessAccepted)
                {
                    foreach (var sig in TargetedSignals)
                    {
                        add("base", f, sig, "config");
                    }
                }

                foreach (var f in TargetedProbes)
                {
                    foreach (var sig in new[] { "lftone-mid-same", "intnoise-full-indep" })
                    {
                        jobs.Add(new Job("base", 'L', f, sig, BaseProps('L'), "config", Probe: true));
                    }
                }

                break;
            case "complexity":
                foreach (var f in LosslessAccepted)
                {
                    foreach (var sig in TargetedSignals)
                    {
                        foreach (uint c in f == stereo || f == high || f == surround ? new uint[] { 25, 50, 75, 100 } : new uint[] { 100 })
                        {
                            add($"cx{c}", f, sig, "config", ("CONSTRAINENCCOMPLEXITY", true), ("ENCCOMPLEXITY", c));
                        }
                    }
                }

                break;
            case "properties":
                foreach (var f in new[] { stereo, high })
                {
                    foreach (var sig in new[] { "intnoise-full-same", "lfstack-mid-indep" })
                    {
                        foreach (var (id, props) in Singles('L'))
                        {
                            add(id, f, sig, "config", props);
                        }
                    }
                }

                break;
            default:
                throw new ArgumentException("Unknown targeted part " + part);
        }
    }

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

        if (plan == "lowrate")
        {
            // The low bitrates of the Professional encoder, whose files keep the upper part of the spectrum in the extended header (docs/design/wma-pro-decoding.md, "Round 7"),
            // the low VBR qualities and the lowest 5.1 bitrates. The encoder refuses mono and the rates below 32 kHz (run 51207005540).
            if (codec == 'P')
            {
                string[] signals =
                {
                    "speech", "noise", "clicks", "tones", "quiet", "arnoise-mid-corr", "arnoise-mid-same", "arnoise-mid-anti", "switch-full-indep", "arnoise-mid-left", "switch-full-left",
                };
                foreach (string signal in signals)
                {
                    foreach (var (rate, kbps) in new[] { (44100, 48), (44100, 64), (44100, 80), (44100, 96), (48000, 48), (48000, 64), (48000, 80), (48000, 96), (32000, 32) })
                    {
                        Add($"{kbps}k", new Fmt(2, rate, 16), signal, "config");
                        jobs[^1] = jobs[^1] with { TargetBytes = kbps * 125 };
                    }

                    foreach (uint q in new uint[] { 10, 25, 50 })
                    {
                        Add($"vbrq{q}", new Fmt(2, 44100, 24), signal, "config", ("VBRENABLED", true), ("CONSTRAIN_ENUMERATED_VBRQUALITY", true), ("DESIRED_VBRQUALITY", q));
                    }
                }

                foreach (string signal in new[] { "noise", "arnoise-mid-corr" })
                {
                    foreach (int kbps in new[] { 96, 128, 192 })
                    {
                        Add($"{kbps}k", new Fmt(6, 48000, 24), signal, "config");
                        jobs[^1] = jobs[^1] with { TargetBytes = kbps * 125 };
                    }
                }
            }

            return jobs;
        }

        if (plan == "wma32k")
        {
            // The 32 kbit/s mode of the Professional encoder, codec data word C6 20 (docs/design/wma-pro-decoding.md, "The 32 kbit/s mode").
            if (codec == 'P')
            {
                const string Tail = "-2ch-32000-16.wav";
                foreach (string path in Directory.GetFiles(SignalFolder, "*" + Tail).Order(StringComparer.Ordinal))
                {
                    Add("32k", new Fmt(2, 32000, 16), Path.GetFileName(path)[..^Tail.Length], "config");
                    jobs[^1] = jobs[^1] with { TargetBytes = 4000 };
                }
            }

            return jobs;
        }

        if (plan == "video")
        {
            // The targeted signals, tones and speech at the defaults, and four of them at the highest complexity: each run without video and beside the two kinds of video
            // (docs/development.md, "WMA audio beside video").
            Seconds = 2;
            foreach (var f in new[] { new Fmt(2, 44100, 16), new Fmt(2, 44100, 24), new Fmt(6, 48000, 24) })
            {
                foreach (string signal in TargetedSignals.Concat(new[] { "tones", "speech", "extremes" }))
                {
                    Add("base", f, signal, "config");
                }

                foreach (string signal in new[] { "arnoise-mid-indep", "lftone-full-same", "int2noise-full-anti", "speech" })
                {
                    Add("complexity100", f, signal, "config", ("CONSTRAINENCCOMPLEXITY", true), ("ENCCOMPLEXITY", 100u));
                }
            }

            return jobs;
        }

        if (plan == "targeted")
        {
            throw new ArgumentException("The plan targeted needs a part: targeted-base, targeted-complexity or targeted-properties.");
        }

        if (plan.StartsWith("targeted-", StringComparison.Ordinal))
        {
            // Signals a short-term predictor could win on (wma_signals.py, "Targeted kinds"), through the Lossless encoder: "base" (every format and signal at the defaults, and the formats
            // the encoder has no mode for), "complexity" (the constrained complexities 25 to 100) and "properties" (every single setting of the full plan, two formats, two signals).
            if (codec == 'L')
            {
                BuildTargeted(plan["targeted-".Length..], Add, jobs);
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

        var single = Singles(codec);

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

    // Single properties, one setting at a time from the defaults.
    private static List<(string Id, (string, object)[] Props)> Singles(char codec)
    {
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

        return single;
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
