using Encspect.Core;

namespace Encspect.Formats.Aac;

// Reads uniDrcConfig() (ISO/IEC 23003-4:2025 Table 57, with the tables it names) and loudnessInfoSet() (Table 58) from the configuration of a USAC stream, into nodes and the model of
// MpegDrc.cs. The structure follows libxaac's decoder/drc_src (Apache License 2.0, THIRD-PARTY-NOTICES.md), whose field widths are checked against the specification's tables. What the
// reader cannot follow ends the payload as unreadable, with the nodes read up to there; an extension of a kind it has no syntax for is skipped by its declared size. Nothing read is applied.
internal static class MpegDrcReader
{
    private const int MaxDownmixes = 127;

    // Reads a uniDrcConfig() that starts at the current position of f and ends at bit end; leaves f after the last field read. Adds its node to parent.
    public static MpegDrcConfig ReadConfig(BitFields f, int end, Node parent, Action<Severity, string, string, Node> report)
    {
        int start = f.Position;
        var holder = new Node("UniDrcConfig", 0, 0);
        var b = new Bits(f, Math.Min(end, f.Length));
        var state = new ConfigState();
        string? problem = null;
        try
        {
            ReadConfigBody(b, holder, state);
        }
        catch (EndOfStreamException)
        {
            problem = "ends inside a field";
        }
        catch (InvalidDataException e)
        {
            problem = e.Message;
        }

        int endRead = f.Position;
        Node node = f.Span("UniDrcConfig", start, $"{Counts.Of(state.Instructions.Count, "DRC set", "DRC sets")}, {Counts.Of(state.Downmixes.Count, "downmix", "downmixes")}", Explain.DrcConfig, holder, Topics.MpegDrc);
        parent.Add(node);
        if (problem is not null)
        {
            report(Severity.Warning, "aac.drc-config-unreadable", $"The uniDrcConfig {problem} and is read no further.", node);
        }
        else if (state.ExtensionSizeMismatch)
        {
            report(Severity.Info, "aac.drc-config-extension-size", "A uniDrcConfig extension ends elsewhere than its declared size says; the next field is read where the declared size ends, or where the body ends when that is later.", node);
        }

        foreach (DrcInstructions set in state.Instructions)
        {
            if ((set.Effect & 0xF000) != 0 || ((set.Effect & 0xC00) != 0 && (set.Effect & 0x3FF) != 0) || (set.Effect & 0xC00) == 0xC00)
            {
                report(Severity.Info, "aac.drc-reserved-effect", $"The DRC set {set.SetId} has drcSetEffect bits that Table A.46 reserves, or a ducking effect together with others (ISO/IEC 23003-4:2025 A.6.8).", node);
                break;
            }
        }

        return new MpegDrcConfig(Extract(f, start, endRead))
        {
            SampleRate = state.SampleRate,
            BaseChannelCount = state.BaseChannels,
            Downmixes = state.Downmixes,
            Coefficients = state.Coefficients,
            Instructions = state.Instructions,
            IsComplete = problem is null,
        };
    }

    // Reads a loudnessInfoSet() that starts at the current position of f and ends at bit end. Adds its node to parent.
    public static LoudnessInfoSet ReadLoudness(BitFields f, int end, Node parent, Action<Severity, string, string, Node> report)
    {
        int start = f.Position;
        var holder = new Node("LoudnessInfoSet", 0, 0);
        var b = new Bits(f, Math.Min(end, f.Length));
        var infos = new List<LoudnessInfo>();
        string? problem = null;
        var found = new List<(string Code, string Message)>();
        try
        {
            int albums = (int)b.Read(holder, "Album Loudness Entries", 6, Explain.LoudnessAlbumCount, v => NodeValue.Integer(v, "entries", "entry"));
            int count = (int)b.Read(holder, "Loudness Entries", 6, Explain.LoudnessCount, v => NodeValue.Integer(v, "entries", "entry"));
            for (int i = 0; i < albums; i++)
            {
                infos.Add(ReadLoudnessInfo(b, holder, true, false, found));
            }

            for (int i = 0; i < count; i++)
            {
                infos.Add(ReadLoudnessInfo(b, holder, false, false, found));
            }

            if (b.Flag(holder, "HasExtension", Explain.LoudnessExtensionPresent))
            {
                ReadLoudnessExtensions(b, holder, infos, found);
            }
        }
        catch (EndOfStreamException)
        {
            problem = "ends inside a field";
        }
        catch (InvalidDataException e)
        {
            problem = e.Message;
        }

        int endRead = f.Position;
        Node node = f.Span("LoudnessInfoSet", start, $"{Counts.Of(infos.Count, "entry", "entries")}", Explain.LoudnessInfoSet, holder, Topics.MpegDrc);
        parent.Add(node);
        if (problem is not null)
        {
            report(Severity.Warning, "aac.loudness-unreadable", $"The loudnessInfoSet {problem} and is read no further.", node);
        }

        foreach ((string code, string message) in found.DistinctBy(x => x.Code))
        {
            report(Severity.Warning, code, message, node);
        }

        return new LoudnessInfoSet(infos, Extract(f, start, endRead), problem is null);
    }

    private static void ReadConfigBody(Bits b, Node n, ConfigState s)
    {
        if (b.Flag(n, "HasSampleRate", Explain.DrcSampleRatePresent))
        {
            s.SampleRate = (int)b.Read(n, "Sample Rate", 18, Explain.DrcSampleRate, v => NodeValue.Integer(v + 1000, "Hz")) + 1000;
        }

        int downmixCount = (int)b.Read(n, "Downmix Instructions", 7, Explain.DrcDownmixCount, v => NodeValue.Integer(v, "downmixes", "downmix"));
        int basicCoefficients = 0;
        int basicInstructions = 0;
        if (b.Flag(n, "HasBasicDescription", Explain.DrcBasicPresent))
        {
            basicCoefficients = (int)b.Read(n, "Basic Coefficients", 3, Explain.DrcBasicCoefficientsCount);
            basicInstructions = (int)b.Read(n, "Basic Instructions", 4, Explain.DrcBasicInstructionsCount);
        }

        int coefficientCount = (int)b.Read(n, "Coefficient Sets", 3, Explain.DrcCoefficientsCount);
        int instructionCount = (int)b.Read(n, "DRC Instructions", 6, Explain.DrcInstructionsCount);
        ReadChannelLayout(b, n, s);
        for (int i = 0; i < downmixCount; i++)
        {
            s.Downmixes.Add(ReadDownmix(b, n, s, false));
        }

        for (int i = 0; i < basicCoefficients; i++)
        {
            int at = b.Position;
            var one = new Node("DrcCoefficientsBasic", 0, 0);
            b.Read(one, "DRC Location", 4, Explain.DrcLocation);
            b.Read(one, "DRC Characteristic", 7, Explain.DrcCharacteristic);
            n.Add(b.Span("DrcCoefficientsBasic", at, null, Explain.DrcCoefficientsBasic, one));
        }

        for (int i = 0; i < basicInstructions; i++)
        {
            s.Instructions.Add(ReadBasicInstructions(b, n));
        }

        for (int i = 0; i < coefficientCount; i++)
        {
            s.Coefficients.Add(ReadCoefficients(b, n, false));
        }

        for (int i = 0; i < instructionCount; i++)
        {
            s.Instructions.Add(ReadInstructions(b, n, s, false));
        }

        if (b.Flag(n, "HasExtension", Explain.DrcConfigExtensionPresent))
        {
            ReadConfigExtensions(b, n, s);
        }
    }

    private static void ReadChannelLayout(Bits b, Node n, ConfigState s)
    {
        int at = b.Position;
        var one = new Node("ChannelLayout", 0, 0);
        s.BaseChannels = (int)b.Read(one, "Base Channel Count", 7, Explain.DrcBaseChannelCount, v => NodeValue.Integer(v, "channels", "channel"));
        if (s.BaseChannels == 0)
        {
            throw new InvalidDataException("states no base channels");
        }

        if (b.Flag(one, "HasLayoutSignaling", Explain.DrcLayoutSignaling))
        {
            long layout = b.Read(one, "Defined Layout", 8, Explain.DrcDefinedLayout);
            if (layout == 0)
            {
                for (int i = 0; i < s.BaseChannels; i++)
                {
                    b.Read(one, "Speaker Position", 7, Explain.DrcSpeakerPosition);
                }
            }
        }

        n.Add(b.Span("ChannelLayout", at, NodeValue.Integer(s.BaseChannels, "channels", "channel"), Explain.DrcChannelLayout, one));
    }

    private static DownmixInstructions ReadDownmix(Bits b, Node n, ConfigState s, bool isV1)
    {
        int at = b.Position;
        var one = new Node("DownmixInstructions", 0, 0);
        int id = (int)b.Read(one, "Downmix ID", 7, Explain.DrcDownmixId);
        int target = (int)b.Read(one, "Target Channel Count", 7, Explain.DrcTargetChannelCount, v => NodeValue.Integer(v, "channels", "channel"));
        int layout = (int)b.Read(one, "Target Layout", 8, Explain.DrcTargetLayout);
        bool coefficients = b.Flag(one, "HasDownmixCoefficients", Explain.DrcDownmixCoefficientsPresent);
        if (coefficients)
        {
            int coefficientAt = b.Position;
            if (isV1)
            {
                b.Skip(4);
            }

            long width = (isV1 ? 5L : 4L) * target * s.BaseChannels;
            if (width > b.Remaining)
            {
                throw new EndOfStreamException();
            }

            b.Skip((int)width);
            one.Add(b.Span("Downmix Coefficients", coefficientAt, NodeValue.Integer((long)target * s.BaseChannels, "coefficients", "coefficient"), Explain.DrcDownmixCoefficients, null));
        }

        Node node = b.Span(isV1 ? "DownmixInstructionsV1" : "DownmixInstructions", at, $"downmix {id}", isV1 ? Explain.DrcDownmixInstructionsV1 : Explain.DrcDownmixInstructions, one);
        n.Add(node);
        if (s.Downmixes.Count(d => d.IsV1 == isV1) >= MaxDownmixes)
        {
            throw new InvalidDataException("states more downmixes than it can number");
        }

        return new DownmixInstructions(id, target, layout, coefficients, isV1);
    }

    private static DrcInstructions ReadBasicInstructions(Bits b, Node n)
    {
        int at = b.Position;
        var one = new Node("DrcInstructionsBasic", 0, 0);
        int setId = (int)b.Read(one, "DRC Set ID", 6, Explain.DrcSetId);
        int location = (int)b.Read(one, "DRC Location", 4, Explain.DrcLocation);
        int downmix = (int)b.Read(one, "Downmix ID", 7, Explain.DrcInstructionsDownmixId);
        int additional = ReadAdditionalDownmixes(b, one);
        int effect = ReadEffect(b, one);
        if ((effect & 0xC00) == 0 && b.Flag(one, "HasLimiterPeakTarget", Explain.DrcLimiterPeakPresent))
        {
            b.Read(one, "Limiter Peak Target", 8, Explain.DrcLimiterPeakTarget, v => NodeValue.Decimal(-v / 8.0, 3, "dB"));
        }

        ReadTargetLoudness(b, one);
        n.Add(b.Span("DrcInstructionsBasic", at, $"DRC set {setId}", Explain.DrcInstructionsBasic, one));
        return new DrcInstructions(false, setId, location, downmix, additional, effect, 0, -1, false, true);
    }

    private static int ReadAdditionalDownmixes(Bits b, Node one)
    {
        if (!b.Flag(one, "HasAdditionalDownmixIds", Explain.DrcAdditionalDownmixPresent))
        {
            return 0;
        }

        int count = (int)b.Read(one, "Additional Downmix IDs", 3, Explain.DrcAdditionalDownmixCount);
        for (int i = 0; i < count; i++)
        {
            b.Read(one, "Additional Downmix ID", 7, Explain.DrcInstructionsDownmixId);
        }

        return count;
    }

    private static int ReadEffect(Bits b, Node one) =>
        (int)b.Read(one, "DRC Set Effect", 16, Explain.DrcSetEffect, v => NodeValue.Text(MpegDrcTables.EffectNames((int)v)));

    private static void ReadTargetLoudness(Bits b, Node one)
    {
        if (b.Flag(one, "HasTargetLoudness", Explain.DrcTargetLoudnessPresent))
        {
            b.Read(one, "Target Loudness Upper", 6, Explain.DrcTargetLoudnessUpper, v => NodeValue.Integer(v - 63, "LUFS"));
            if (b.Flag(one, "HasTargetLoudnessLower", Explain.DrcTargetLoudnessLowerPresent))
            {
                b.Read(one, "Target Loudness Lower", 6, Explain.DrcTargetLoudnessLower, v => NodeValue.Integer(v - 63, "LUFS"));
            }
        }
    }

    // drcCoefficientsUniDrc() and drcCoefficientsUniDrcV1() (Tables 67 and 68), with the gain sets they hold (the same tables) and the sequences they number.
    private static DrcCoefficients ReadCoefficients(Bits b, Node n, bool isV1)
    {
        int at = b.Position;
        var one = new Node("DrcCoefficientsUniDrc", 0, 0);
        int location = (int)b.Read(one, "DRC Location", 4, Explain.DrcLocation);
        int? frameSize = null;
        if (b.Flag(one, "HasFrameSize", Explain.DrcFrameSizePresent))
        {
            frameSize = (int)b.Read(one, "DRC Frame Size", 15, Explain.DrcFrameSize, v => NodeValue.Integer(v + 1, "samples", "sample")) + 1;
        }

        int declaredSequences = 0;
        if (isV1)
        {
            ReadSplitCharacteristics(b, one, "Left");
            ReadSplitCharacteristics(b, one, "Right");
            ReadShapeFilters(b, one);
            declaredSequences = (int)b.Read(one, "Gain Sequences", 6, Explain.DrcGainSequenceCount, v => NodeValue.Integer(v, "sequences", "sequence"));
        }

        int setCount = (int)b.Read(one, "Gain Sets", 6, Explain.DrcGainSetCount, v => NodeValue.Integer(v, "gain sets", "gain set"));
        var sets = new List<GainSet>();
        var sequences = new List<GainSequence>();
        var mapped = new Dictionary<int, GainSequence>();
        int sequenceIndex = -1;
        for (int i = 0; i < setCount; i++)
        {
            sets.Add(ReadGainSet(b, one, isV1, ref sequenceIndex, sequences, mapped));
        }

        if (isV1)
        {
            sequences.Clear();
            for (int i = 0; i < declaredSequences; i++)
            {
                sequences.Add(mapped.TryGetValue(i, out GainSequence? known) ? known : GainSequence.Default);
            }
        }

        n.Add(b.Span(isV1 ? "DrcCoefficientsUniDrcV1" : "DrcCoefficientsUniDrc", at, Counts.Of(setCount, "gain set", "gain sets"), isV1 ? Explain.DrcCoefficientsUniDrcV1 : Explain.DrcCoefficientsUniDrc, one));
        return new DrcCoefficients(isV1, location, frameSize, sets, sequences);
    }

    private static GainSet ReadGainSet(Bits b, Node n, bool isV1, ref int sequenceIndex, List<GainSequence> sequences, Dictionary<int, GainSequence> mapped)
    {
        int at = b.Position;
        var one = new Node("GainSetParams", 0, 0);
        int profile = (int)b.Read(one, "Gain Coding Profile", 2, Explain.DrcGainCodingProfile, v => NodeValue.Text(MpegDrcTables.ProfileName((int)v)));
        int interpolation = (int)b.Read(one, "Gain Interpolation Type", 1, Explain.DrcGainInterpolation, v => NodeValue.Text(v == 0 ? "0 (spline)" : "1 (linear)"));
        bool fullFrame = b.Flag(one, "HasFullFrame", Explain.DrcFullFrame);
        bool timeAlignment = b.Flag(one, "HasTimeAlignment", Explain.DrcTimeAlignment);
        int timeDeltaMin = 0;
        if (b.Flag(one, "HasTimeDeltaMin", Explain.DrcTimeDeltaMinPresent))
        {
            timeDeltaMin = (int)b.Read(one, "Time Delta Min", 11, Explain.DrcTimeDeltaMin, v => NodeValue.Integer(v + 1, "samples", "sample")) + 1;
        }

        var parameters = new GainSequence(profile, interpolation, fullFrame, timeAlignment, timeDeltaMin);
        var indexes = new List<int>();
        int bandCount = 1;
        if (profile == 3)
        {
            sequenceIndex++;
            indexes.Add(sequenceIndex);
            if (isV1)
            {
                mapped[sequenceIndex] = parameters;
            }
            else
            {
                sequences.Add(parameters);
            }
        }
        else
        {
            bandCount = (int)b.Read(one, "Band Count", 4, Explain.DrcBandCount);
            bool frequencyBands = false;
            if (bandCount > 1)
            {
                frequencyBands = b.Read(one, "DRC Band Type", 1, Explain.DrcBandType, v => NodeValue.Text(v == 0 ? "0 (subband index)" : "1 (crossover frequency)")) != 0;
            }

            for (int band = 0; band < bandCount; band++)
            {
                if (isV1)
                {
                    sequenceIndex = b.Flag(one, "HasSequenceIndex", Explain.DrcSequenceIndexPresent)
                        ? (int)b.Read(one, "Gain Sequence Index", 6, Explain.DrcGainSequenceIndex)
                        : sequenceIndex + 1;
                    mapped[sequenceIndex] = parameters;
                    if (b.Flag(one, "HasCharacteristic", Explain.DrcCharacteristicPresent))
                    {
                        if (b.Flag(one, "HasCicpCharacteristic", Explain.DrcCharacteristicIsCicp))
                        {
                            b.Read(one, "DRC Characteristic", 7, Explain.DrcCharacteristic);
                        }
                        else
                        {
                            b.Read(one, "Left Characteristic Index", 4, Explain.DrcCharacteristicIndex);
                            b.Read(one, "Right Characteristic Index", 4, Explain.DrcCharacteristicIndex);
                        }
                    }
                }
                else
                {
                    sequenceIndex++;
                    sequences.Add(parameters);
                    b.Read(one, "DRC Characteristic", 7, Explain.DrcCharacteristic);
                }

                indexes.Add(sequenceIndex);
            }

            for (int band = 1; band < bandCount; band++)
            {
                if (frequencyBands)
                {
                    b.Read(one, "Crossover Frequency Index", 4, Explain.DrcCrossoverFrequencyIndex);
                }
                else
                {
                    b.Read(one, "Start Subband Index", 10, Explain.DrcStartSubbandIndex);
                }
            }
        }

        n.Add(b.Span("GainSetParams", at, Counts.Of(bandCount, "band", "bands"), Explain.DrcGainSetParams, one));
        return new GainSet(parameters, bandCount, indexes);
    }

    private static void ReadSplitCharacteristics(Bits b, Node n, string side)
    {
        int at = b.Position;
        if (b.Take(1) == 0)
        {
            n.Add(b.SpanFrom($"{side} Characteristics", at, "none", Explain.DrcSplitCharacteristics));
            return;
        }

        int count = (int)b.Take(4);
        for (int i = 0; i < count; i++)
        {
            if (b.Take(1) == 0)
            {
                b.Skip(6 + 8 + 1);
            }
            else
            {
                int nodes = (int)b.Take(2) + 1;
                b.Skip(nodes * 13);
            }
        }

        n.Add(b.SpanFrom($"{side} Characteristics", at, Counts.Of(count, "characteristic", "characteristics"), Explain.DrcSplitCharacteristics));
    }

    private static void ReadShapeFilters(Bits b, Node n)
    {
        int at = b.Position;
        if (b.Take(1) == 0)
        {
            n.Add(b.SpanFrom("Shape Filters", at, "none", Explain.DrcShapeFilters));
            return;
        }

        int count = (int)b.Take(4);
        for (int i = 0; i < count; i++)
        {
            for (int filter = 0; filter < 4; filter++)
            {
                if (b.Take(1) != 0)
                {
                    b.Skip(5);
                }
            }
        }

        n.Add(b.SpanFrom("Shape Filters", at, Counts.Of(count, "filter", "filters"), Explain.DrcShapeFilters));
    }

    // drcInstructionsUniDrc() and drcInstructionsUniDrcV1() (Tables 72 and 73).
    private static DrcInstructions ReadInstructions(Bits b, Node n, ConfigState s, bool isV1)
    {
        int at = b.Position;
        var one = new Node("DrcInstructionsUniDrc", 0, 0);
        int setId = (int)b.Read(one, "DRC Set ID", 6, Explain.DrcSetId);
        if (isV1)
        {
            b.Read(one, "DRC Set Complexity Level", 4, Explain.DrcSetComplexity);
        }

        int location = (int)b.Read(one, "DRC Location", 4, Explain.DrcLocation);
        bool downmixPresent = !isV1 || b.Flag(one, "HasDownmixId", Explain.DrcDownmixIdPresent);
        int downmix = 0;
        int additional = 0;
        bool appliesToDownmix = false;
        if (downmixPresent)
        {
            downmix = (int)b.Read(one, "Downmix ID", 7, Explain.DrcInstructionsDownmixId);
            appliesToDownmix = isV1 ? b.Flag(one, "DrcAppliesToDownmix", Explain.DrcAppliesToDownmix) : downmix != 0;
            additional = ReadAdditionalDownmixes(b, one);
        }

        int effect = ReadEffect(b, one);
        bool ducking = (effect & 0xC00) != 0;
        if (!ducking && b.Flag(one, "HasLimiterPeakTarget", Explain.DrcLimiterPeakPresent))
        {
            b.Read(one, "Limiter Peak Target", 8, Explain.DrcLimiterPeakTarget, v => NodeValue.Decimal(-v / 8.0, 3, "dB"));
        }

        ReadTargetLoudness(b, one);
        int dependsOn = -1;
        bool noIndependentUse = false;
        if (b.Flag(one, "HasDependsOnDrcSet", Explain.DrcDependsOnPresent))
        {
            dependsOn = (int)b.Read(one, "Depends On DRC Set", 6, Explain.DrcDependsOnSet);
        }
        else
        {
            noIndependentUse = b.Flag(one, "HasNoIndependentUse", Explain.DrcNoIndependentUse);
        }

        if (isV1)
        {
            b.Flag(one, "RequiresEq", Explain.DrcRequiresEq);
        }

        DrcCoefficients? coefficients = Select(s.Coefficients, location);
        int channels = s.BaseChannels;
        bool anyDownmix = downmix == 127 || additional > 0;
        if (!ducking && (!isV1 || appliesToDownmix) && downmix != 0 && downmix != 127 && additional == 0)
        {
            DownmixInstructions? found = s.Downmixes.FirstOrDefault(d => d.Id == downmix) ?? throw new InvalidDataException("refers to a downmix it does not state");
            channels = found.TargetChannelCount;
        }
        else if (!ducking && (!isV1 || appliesToDownmix) && anyDownmix)
        {
            channels = 1;
        }

        int assignmentAt = b.Position;
        var indexes = new List<int>();
        for (int c = 0; c < channels;)
        {
            int index = (int)b.Take(6) - 1;
            if (ducking)
            {
                ReadDuckingScaling(b);
                c++;
                indexes.Add(index);
                if (b.Take(1) == 1)
                {
                    int repeat = (int)b.Take(5) + 1;
                    for (int k = 0; k < repeat; k++, c++)
                    {
                        indexes.Add(index);
                    }
                }
            }
            else
            {
                bool repeatFlag = b.Take(1) == 1;
                c++;
                indexes.Add(index);
                if (repeatFlag)
                {
                    int repeat = (int)b.Take(5) + 1;
                    for (int k = 0; k < repeat; k++, c++)
                    {
                        indexes.Add(index);
                    }
                }
            }

            if (c > channels)
            {
                throw new InvalidDataException("assigns more gain sets than the layout has channels");
            }
        }

        // The channel groups are the distinct gain set indexes read (Table 15), whatever the number of channels the assignment covered.
        List<int> groupSets = indexes.Where(i => i >= 0).Distinct().ToList();
        one.Add(b.Span("Gain Set Assignment", assignmentAt, Counts.Of(indexes.Count, "channel", "channels"), Explain.DrcGainSetAssignment, null));
        if (!ducking)
        {
            foreach (int index in groupSets)
            {
                int bands = coefficients is not null && index < coefficients.GainSets.Count ? coefficients.GainSets[index].BandCount : 1;
                ReadGainModifiers(b, one, isV1, bands);
            }
        }

        n.Add(b.Span(isV1 ? "DrcInstructionsUniDrcV1" : "DrcInstructionsUniDrc", at, $"DRC set {setId}", isV1 ? Explain.DrcInstructionsUniDrcV1 : Explain.DrcInstructionsUniDrc, one));
        return new DrcInstructions(isV1, setId, location, downmix, additional, effect, groupSets.Count, dependsOn, noIndependentUse);
    }

    private static void ReadDuckingScaling(Bits b)
    {
        if (b.Take(1) == 1)
        {
            b.Skip(4);
        }
    }

    private static void ReadGainModifiers(Bits b, Node n, bool isV1, int bands)
    {
        int at = b.Position;
        if (isV1)
        {
            for (int band = 0; band < bands; band++)
            {
                if (b.Take(1) == 1)
                {
                    b.Skip(4);
                }

                if (b.Take(1) == 1)
                {
                    b.Skip(4);
                }

                if (b.Take(1) == 1)
                {
                    b.Skip(8);
                }

                if (b.Take(1) == 1)
                {
                    b.Skip(6);
                }
            }

            if (bands == 1 && b.Take(1) == 1)
            {
                b.Skip(4);
            }
        }
        else
        {
            if (b.Take(1) == 1)
            {
                b.Skip(8);
            }

            if (b.Take(1) == 1)
            {
                b.Skip(6);
            }
        }

        n.Add(b.SpanFrom("Gain Modifiers", at, Counts.Of(bands, "band", "bands"), Explain.DrcGainModifiers));
    }

    // The extensions of uniDrcConfig (Table 75): types 1 (parametric DRC) and 3 (version 2) are skipped by their declared size, shown as a node; type 2 (the V1 extension) is read as far as the DRC sets go and type 4 (leveling) in full.
    private static void ReadConfigExtensions(Bits b, Node n, ConfigState s)
    {
        int at = b.Position;
        var one = new Node("UniDrcConfigExtension", 0, 0);
        int count = 0;
        while (true)
        {
            int type = (int)b.Read(one, "Extension Type", 4, Explain.DrcConfigExtensionType, v => NodeValue.Text(MpegDrcTables.ConfigExtensionName((int)v)));
            if (type == 0)
            {
                break;
            }

            int sizeBits = (int)b.Take(4) + 4;
            long size = b.Take(sizeBits) + 1;
            one.Add(b.SpanFrom("Extension Size", b.Position - sizeBits - 4, NodeValue.Integer(size, "bits", "bit"), Explain.DrcExtensionSize));
            int bodyStart = b.Position;
            int declaredEnd = (int)Math.Min((long)bodyStart + size, int.MaxValue);
            if (declaredEnd > b.End)
            {
                throw new EndOfStreamException();
            }

            if (type == 4)
            {
                ReadLeveling(b, one, s);
                if (b.Position != declaredEnd)
                {
                    s.ExtensionSizeMismatch = true;
                }

                MoveToDeclaredEnd(b, declaredEnd, s);
            }
            else if (type == 2)
            {
                bool hasEqualization = ReadConfigExtensionV1(b, one, s);
                if (b.Position != declaredEnd && !hasEqualization)
                {
                    s.ExtensionSizeMismatch = true;
                }

                MoveToDeclaredEnd(b, declaredEnd, s);
            }
            else
            {
                b.Skip((int)size);
                one.Add(b.SpanFrom("Skipped Extension", bodyStart, NodeValue.Integer(size, "bits", "bit"), Explain.DrcSkippedExtension));
            }

            count++;
        }

        n.Add(b.Span("UniDrcConfigExtension", at, Counts.Of(count, "extension", "extensions"), Explain.DrcConfigExtension, one));
    }

    // A body that reads past its declared size cannot be moved back to it: the fields after it are read from where the body ended, and the size is reported.
    private static void MoveToDeclaredEnd(Bits b, int declaredEnd, ConfigState s)
    {
        if (b.Position > declaredEnd)
        {
            s.ExtensionSizeMismatch = true;
            return;
        }

        b.MoveTo(declaredEnd);
    }

    // Returns whether loudness equalization or equalization follows, which is skipped by the declared size.
    private static bool ReadConfigExtensionV1(Bits b, Node n, ConfigState s)
    {
        int at = b.Position;
        var one = new Node("DrcExtensionV1", 0, 0);
        if (b.Flag(one, "HasDownmixInstructionsV1", Explain.DrcDownmixV1Present))
        {
            int count = (int)b.Read(one, "Downmix Instructions V1", 7, Explain.DrcDownmixCount, v => NodeValue.Integer(v, "downmixes", "downmix"));
            for (int i = 0; i < count; i++)
            {
                s.Downmixes.Add(ReadDownmix(b, one, s, true));
            }
        }

        if (b.Flag(one, "HasCoefficientsAndInstructionsV1", Explain.DrcCoefficientsV1Present))
        {
            int coefficients = (int)b.Read(one, "Coefficient Sets V1", 3, Explain.DrcCoefficientsCount);
            for (int i = 0; i < coefficients; i++)
            {
                s.Coefficients.Add(ReadCoefficients(b, one, true));
            }

            int instructions = (int)b.Read(one, "DRC Instructions V1", 6, Explain.DrcInstructionsCount);
            for (int i = 0; i < instructions; i++)
            {
                s.Instructions.Add(ReadInstructions(b, one, s, true));
            }
        }

        bool loudEq = b.Flag(one, "HasLoudnessEqualization", Explain.DrcLoudEqPresent);
        bool eq = !loudEq && b.Flag(one, "HasEqualization", Explain.DrcEqPresent);
        n.Add(b.Span("DrcExtensionV1", at, null, Explain.DrcExtensionV1, one));
        return loudEq || eq;
    }

    // levelingInstructions() (Table 91): for each DRC set of the effect "Duck/Level self", whether it has a leveling and a "ducking only" DRC set, which follows as one more instruction.
    private static void ReadLeveling(Bits b, Node n, ConfigState s)
    {
        int at = b.Position;
        var one = new Node("LevelingInstructions", 0, 0);
        foreach (bool isV1 in new[] { false, true })
        {
            foreach (DrcInstructions set in s.Instructions.Where(i => i.IsV1 == isV1 && !i.IsBasic).ToList())
            {
                if ((set.Effect & 0x800) != 0 && b.Flag(one, "HasLeveling", Explain.DrcLevelingPresent) && b.Flag(one, "HasDuckingOnlyDrcSet", Explain.DrcDuckingOnlyPresent))
                {
                    s.Instructions.Add(ReadInstructions(b, one, s, isV1));
                }
            }
        }

        n.Add(b.Span("LevelingInstructions", at, null, Explain.DrcLevelingInstructions, one));
    }

    private static DrcCoefficients? Select(IReadOnlyList<DrcCoefficients> coefficients, int location) =>
        coefficients.LastOrDefault(c => c.IsV1 && c.Location == location) ?? coefficients.LastOrDefault(c => c.Location == location);

    private static LoudnessInfo ReadLoudnessInfo(Bits b, Node n, bool isAlbum, bool isV1, List<(string, string)> found)
    {
        int at = b.Position;
        var one = new Node("LoudnessInfo", 0, 0);
        int drcSet = (int)b.Read(one, "DRC Set ID", 6, Explain.LoudnessDrcSetId);
        int? eqSet = null;
        if (isV1)
        {
            eqSet = (int)b.Read(one, "EQ Set ID", 6, Explain.LoudnessEqSetId);
        }

        int downmix = (int)b.Read(one, "Downmix ID", 7, Explain.LoudnessDownmixId);
        double? samplePeak = null;
        if (b.Flag(one, "HasSamplePeak", Explain.LoudnessSamplePeakPresent))
        {
            long coded = b.Read(one, "Sample Peak Level", 12, Explain.LoudnessSamplePeak, v => v == 0 ? NodeValue.Text("0 (undefined)") : NodeValue.Decimal(LoudnessInfoTables.PeakNumber(v), 5, "dBFS"));
            samplePeak = coded == 0 ? null : LoudnessInfoTables.PeakNumber(coded);
        }

        double? truePeak = null;
        int truePeakSystem = 0;
        int truePeakReliability = 0;
        if (b.Flag(one, "HasTruePeak", Explain.LoudnessTruePeakPresent))
        {
            long coded = b.Read(one, "True Peak Level", 12, Explain.LoudnessTruePeak, v => v == 0 ? NodeValue.Text("0 (undefined)") : NodeValue.Decimal(LoudnessInfoTables.PeakNumber(v), 5, "dBTP"));
            truePeak = coded == 0 ? null : LoudnessInfoTables.PeakNumber(coded);
            truePeakSystem = (int)b.Read(one, "True Peak Measurement System", 4, Explain.LoudnessMeasurementSystem, v => NodeValue.Text(LoudnessInfoTables.MeasurementSystemName((int)v)));
            if (truePeakSystem > 6)
            {
                found.Add(("aac.loudness-reserved-system", "A true peak states a measurement system that Table A.51 reserves or does not permit."));
            }

            truePeakReliability = (int)b.Read(one, "True Peak Reliability", 2, Explain.LoudnessReliability, v => NodeValue.Text(LoudnessInfoTables.ReliabilityName((int)v)));
        }

        int measurements = (int)b.Read(one, "Measurements", 4, Explain.LoudnessMeasurementCount, v => NodeValue.Integer(v, "measurements", "measurement"));
        var list = new List<LoudnessMeasurement>();
        for (int i = 0; i < measurements; i++)
        {
            list.Add(ReadMeasurement(b, one, found));
        }

        n.Add(b.Span(isV1 ? "LoudnessInfoV1" : "LoudnessInfo", at, $"DRC set {drcSet}, downmix {downmix}{(isAlbum ? ", album" : string.Empty)}", isAlbum ? Explain.LoudnessInfoAlbum : Explain.LoudnessInfo, one));
        return new LoudnessInfo(isAlbum, isV1, drcSet, downmix, samplePeak, truePeak, list) { TruePeakSystem = truePeakSystem, TruePeakReliability = truePeakReliability, EqSetId = eqSet };
    }

    private static LoudnessMeasurement ReadMeasurement(Bits b, Node n, List<(string, string)> found)
    {
        int at = b.Position;
        var one = new Node("LoudnessMeasurement", 0, 0);
        int method = (int)b.Read(one, "Method Definition", 4, Explain.LoudnessMethodDefinition, v => NodeValue.Text(LoudnessInfoTables.MethodName((int)v)));
        if (method > 9)
        {
            found.Add(("aac.loudness-reserved-method", "A loudness measurement uses a method definition that Table A.50 reserves, so its value and the fields after it cannot be read."));
            throw new InvalidDataException("uses a reserved loudness method definition");
        }

        int width = MpegDrcTables.MethodWidth(method);
        long coded = b.Read(one, "Method Value", width, Explain.LoudnessMethodValue, v => LoudnessInfoTables.MethodValue(method, v));
        int system = (int)b.Read(one, "Measurement System", 4, Explain.LoudnessMeasurementSystem, v => NodeValue.Text(LoudnessInfoTables.MeasurementSystemName((int)v)));
        if (system > 6)
        {
            found.Add(("aac.loudness-reserved-system", "A loudness measurement states a measurement system that Table A.51 reserves or does not permit."));
        }

        int reliability = (int)b.Read(one, "Reliability", 2, Explain.LoudnessReliability, v => NodeValue.Text(LoudnessInfoTables.ReliabilityName((int)v)));
        n.Add(b.Span("LoudnessMeasurement", at, LoudnessInfoTables.MethodValue(method, coded), Explain.LoudnessMeasurement, one));
        return new LoudnessMeasurement(method, LoudnessInfoTables.MethodNumber(method, coded), system, reliability);
    }

    // The extensions of loudnessInfoSet (Table 61): type 1 holds the loudnessInfoV1 entries; others are skipped by their declared size.
    private static void ReadLoudnessExtensions(Bits b, Node n, List<LoudnessInfo> infos, List<(string, string)> found)
    {
        int at = b.Position;
        var one = new Node("LoudnessInfoSetExtension", 0, 0);
        while (true)
        {
            int type = (int)b.Read(one, "Extension Type", 4, Explain.LoudnessExtensionType, v => NodeValue.Text(v switch { 0 => "0 (end)", 1 => "1 (equalization)", _ => $"{v} (reserved)" }));
            if (type == 0)
            {
                break;
            }

            int sizeBits = (int)b.Take(4) + 4;
            long size = b.Take(sizeBits) + 1;
            int declaredEnd = (int)Math.Min((long)b.Position + size, int.MaxValue);
            if (declaredEnd > b.End)
            {
                throw new EndOfStreamException();
            }

            if (type == 1)
            {
                int albums = (int)b.Read(one, "Album Loudness Entries V1", 6, Explain.LoudnessAlbumCount);
                int count = (int)b.Read(one, "Loudness Entries V1", 6, Explain.LoudnessCount);
                for (int i = 0; i < albums; i++)
                {
                    infos.Add(ReadLoudnessInfo(b, one, true, true, found));
                }

                for (int i = 0; i < count; i++)
                {
                    infos.Add(ReadLoudnessInfo(b, one, false, true, found));
                }

                b.MoveTo(declaredEnd);
            }
            else
            {
                b.Skip((int)size);
            }
        }

        n.Add(b.Span("LoudnessInfoSetExtension", at, null, Explain.LoudnessInfoSetExtension, one));
    }

    // The bits from start to end as bytes, the last one padded with zero bits.
    private static byte[] Extract(BitFields f, int start, int end)
    {
        var bytes = new byte[(end - start + 7) / 8];
        ReadOnlySpan<byte> data = f.Bytes.Span;
        for (int bit = start; bit < end; bit++)
        {
            if ((data[bit >> 3] >> (7 - (bit & 7)) & 1) != 0)
            {
                int at = bit - start;
                bytes[at >> 3] |= (byte)(0x80 >> (at & 7));
            }
        }

        return bytes;
    }

    private sealed class ConfigState
    {
        public int? SampleRate { get; set; }

        public int BaseChannels { get; set; }

        public List<DownmixInstructions> Downmixes { get; } = [];

        public List<DrcCoefficients> Coefficients { get; } = [];

        public List<DrcInstructions> Instructions { get; } = [];

        public bool ExtensionSizeMismatch { get; set; }
    }

    // A reader that stops at the end of the payload it was given: a field that runs past it ends the payload as cut short.
    private sealed class Bits(BitFields f, int end)
    {
        public int Position => f.Position;

        public int End => end;

        public int Remaining => end - f.Position;

        public long Take(int width)
        {
            Check(width);
            return f.Take(width);
        }

        public void Skip(int width)
        {
            Check(width);
            f.Skip(width);
        }

        public void MoveTo(int position)
        {
            if (position < f.Position || position > end)
            {
                throw new EndOfStreamException();
            }

            f.Skip(position - f.Position);
        }

        public long Read(Node parent, string name, int width, string description, Func<long, NodeValue?>? describe = null)
        {
            Check(width);
            return f.Read(parent, name, width, description, describe);
        }

        public bool Flag(Node parent, string name, string description)
        {
            Check(1);
            return f.Flag(parent, name, description);
        }

        public Node Span(string name, int start, NodeValue? value, string description, Node? from) => f.Span(name, start, value, description, from);

        // A node over the bits from start to here, without children.
        public Node SpanFrom(string name, int start, NodeValue? value, string description) => f.Span(name, start, value, description);

        private void Check(int width)
        {
            if (width < 0 || width > Remaining)
            {
                throw new EndOfStreamException();
            }
        }
    }
}
