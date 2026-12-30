using Encspect.Core;

namespace Encspect.Formats.Aac;

internal static partial class CodingStatistics
{
    // The statistics of a USAC stream (docs/design/usac.md, "Figures and coding graphs"): the elements and extension elements, the cores of the channel streams and the LPD frames, the
    // FD channel streams' windows and tools, the pairs, SBR, MPEG Surround 2-1-2 and the pre-roll and independent access units. The FD streams' figures are those of AAC's, counted over the FD streams.
    private static CodingNodes AddUsac(Node statistics, BlockLog log, Func<string, NodeValue?, string, string?, Node> cover, StatedLevelList stated, long bytes)
    {
        CodingTally tally = log.Tally;
        StreamSetup setup = log.Setup;
        Node blocks = statistics.Add(cover("Access Units Read", NodeValue.Integer(tally.Blocks, "access units", "access unit"), Explain.StatUsacUnits, Topics.Usac));
        if (tally.DamagedBlocks > 0)
        {
            blocks.Add(cover("Unreadable Access Units", Share(tally.DamagedBlocks, tally.Blocks, "access unit"), Explain.StatDamagedUnits, null));
        }

        Node elements = statistics.Add(cover("Elements", NodeValue.Integer(tally.Elements.Sum(), "elements", "element"), Explain.StatUsacElements, Topics.Usac));
        string[] names = ["SCE", "CPE", "CCE", "LFE", "EXT"];
        for (int id = 0; id < 5; id++)
        {
            if (tally.Elements[id] > 0 && id != 2)
            {
                elements.Add(cover(names[id], NodeValue.Integer(tally.Elements[id], "elements", "element"), Explain.StatElementCount, null));
            }
        }

        UsacNodes usac = new()
        {
            Independent = statistics.Add(cover("Independent Access Units", NodeValue.Integer(tally.IndependentUnits, "access units", "access unit"), Explain.IndependentUnits, Topics.Usac)),
        };
        long[] extensions = tally.UsacExtensions;
        if (extensions.Sum() > 0)
        {
            Node extension = statistics.Add(cover("Extension Elements", NodeValue.Integer(extensions.Sum(), "payloads", "payload"), Explain.StatUsacExtensions, Topics.Usac));
            for (int type = 0; type < extensions.Length; type++)
            {
                if (extensions[type] > 0)
                {
                    extension.Add(cover(BlockReader.UsacExtensionSlotName(type), $"{Count(extensions[type], "payload")}, {Count(tally.UsacExtensionBytes[type], "byte")}", Explain.StatExtension, null));
                }
            }
        }

        if (tally.PreRollUnits > 0)
        {
            usac = usac with
            {
                PreRoll = statistics.Add(cover("Pre-Roll Access Units", $"{Count(tally.PreRollUnits, "access unit")} {(tally.PreRollUnits == 1 ? "carries" : "carry")} {Count(tally.PreRollFrames, "pre-roll access unit")}", Explain.StatPreRoll, Topics.PreRoll)),
            };
        }

        long fd = tally.CoreModes[0];
        long lpd = tally.CoreModes[1];
        long streams = fd + lpd;
        Node? windows = null;
        Node? sizes = null;
        Node? stereo = null;
        Node? shapesNode = null;
        Node? midSideBandsNode = null;
        Node? tnsNode = null;
        Node? bandwidth = null;
        Node? lastCoefficient = null;
        Node? escapes = null;
        if (streams > 0)
        {
            usac = usac with { CoreModes = AddCategories(cover, statistics, "Core Modes", tally.CoreModes, CodingCategories.CoreModes, Explain.StatCoreModes, Topics.Usac, "channel stream") };
        }

        if (lpd > 0)
        {
            usac = usac with
            {
                LpdModes = AddCategories(cover, statistics, "LPD Modes", tally.LpdModes, CodingCategories.LpdModes, Explain.StatLpdModes, Topics.Lpd, "channel stream"),
            };
            long[] types = new long[3];
            for (int mode = 0; mode < 26; mode++)
            {
                types[CodingCategories.LpdFrameTypeOf[mode]] += tally.LpdModes[mode];
            }

            usac = usac with { LpdFrameTypes = AddCategories(cover, statistics, "LPD Frame Types", types, CodingCategories.LpdFrameTypes, Explain.StatLpdFrameTypes, Topics.Lpd, "channel stream") };
            usac = usac with
            {
                AcelpCoreModes = AddCategories(cover, statistics, "ACELP Core Modes", tally.AcelpCoreModes, CodingCategories.AcelpCoreModes, Explain.StatAcelpCoreModes, Topics.Acelp, "channel stream"),
                LpcQuantizerModes = usac.LpdModes is null ? null : AddCategories(cover, usac.LpdModes, "LPC Quantizer Modes", tally.LpcQuantizerModes, CodingCategories.LpcQuantizerModes, Explain.StatLpcQuantizerModes, Topics.Lpd, "LPC filter"),
            };
            if (tally.TcxFrames > 0)
            {
                usac = usac with
                {
                    TcxGlobalGain = AddFigure(cover, statistics, "TCX Global Gain", tally.TcxFrames, "TCX frames", "TCX frame", tally.TcxGainMin, tally.TcxGainMax, tally.TcxGainSum, "steps", Explain.StatTcxGlobalGain, Topics.Lpd),
                    TcxNoiseFactor = AddFigure(cover, statistics, "TCX Noise Factor", tally.TcxFrames, "TCX frames", "TCX frame", tally.TcxNoiseMin, tally.TcxNoiseMax, tally.TcxNoiseSum, "steps", Explain.StatTcxNoiseFactor, Topics.Lpd),
                };
            }

            if (tally.AcelpSubframes > 0)
            {
                statistics.Add(cover("Shortest Pitch", NodeValue.Decimal(tally.AcelpLagMin / 4.0, 2, "samples"), Explain.StatShortestPitch, Topics.Acelp));
                usac = usac with { AcelpPitchLag = statistics.Add(cover("Longest Pitch", NodeValue.Decimal(tally.AcelpLagMax / 4.0, 2, "samples"), Explain.StatLongestPitch, Topics.Acelp)) };
            }
        }

        if (fd > 0)
        {
            windows = statistics.Add(cover("Block Usage", NodeValue.Integer(fd, "channel streams", "channel stream"), Explain.StatWindowSequences, Topics.Windows));
            for (int w = 0; w < 4; w++)
            {
                if (tally.WindowSequences[w] > 0)
                {
                    windows.Add(cover(CodingCategories.WindowSequenceNames[w], Share(tally.WindowSequences[w], fd, "channel stream"), CodingCategories.WindowSequences[w].Description, null));
                }
            }

            sizes = statistics.Add(cover("Block Sizes", NodeValue.Integer(fd, "channel streams", "channel stream"), Explain.StatBlockSizes, Topics.Windows));
            long[] bySize = new long[CodingCategories.Sizes.Length];
            for (int w = 0; w < 4; w++)
            {
                bySize[CodingCategories.SizeOfWindow[w]] += tally.WindowSequences[w];
            }

            for (int size = 0; size < bySize.Length; size++)
            {
                if (bySize[size] > 0)
                {
                    sizes.Add(cover(CodingCategories.Sizes[size].Name, Share(bySize[size], fd, "channel stream"), CodingCategories.Sizes[size].Description, null));
                }
            }

            shapesNode = statistics.Add(cover("Window Shapes", NodeValue.Integer(fd, "channel streams", "channel stream"), Explain.StatWindowShapes, Topics.Windows));
            for (int s = 0; s < 2; s++)
            {
                if (tally.WindowShapes[s] > 0)
                {
                    shapesNode.Add(cover(CodingCategories.WindowShapes[s].Name, Share(tally.WindowShapes[s], fd, "channel stream"), Explain.StatWindowShape, null));
                }
            }

            usac = usac with { NoiseFilling = statistics.Add(cover("Noise Filling", Share(tally.NoiseFilled, fd, "channel stream"), Explain.StatNoiseFilling, Topics.NoiseFilling)) };
            long tns = tally.Tns.Sum();
            tnsNode = statistics.Add(cover("TNS", Share(tns, fd, "channel stream"), Explain.StatTns, Topics.Tns));
            for (int w = 0; w < 4; w++)
            {
                if (tally.WindowSequences[w] > 0)
                {
                    tnsNode.Add(cover(CodingCategories.WindowSequenceNames[w], $"{Number(tally.Tns[w])} of {Number(tally.WindowSequences[w])} ({Tenths(tally.Tns[w], tally.WindowSequences[w])}%)", Explain.StatTnsWindow, null));
                }
            }

            if (tns > 0)
            {
                tnsNode.Add(cover("Filters", NodeValue.Integer(tally.TnsFilters, "filters", "filter"), Explain.StatTnsFilters, null));
            }

            if (tally.TimeWarped > 0)
            {
                statistics.Add(cover("Time Warping", Share(tally.TimeWarped, fd, "channel stream"), Explain.StatTimeWarping, Topics.Usac));
            }

            AddMaxSfb(statistics, "Max SFB (Long Windows)", tally.MaxSfbLong, cover, Explain.StatMaxSfbLong);
            AddMaxSfb(statistics, "Max SFB (Short Windows)", tally.MaxSfbShort, cover, Explain.StatMaxSfbShort);
            if (log.Recorder.Bandwidths.Count > 0)
            {
                SortedDictionary<int, long> hertz = log.Recorder.Bandwidths;
                bandwidth = statistics.Add(cover("Coded Bandwidth", null, Explain.StatCodedBandwidth, Topics.CodedBandwidth));
                bandwidth.Add(cover("Lowest", NodeValue.Integer(hertz.Keys.First(), "Hz"), Explain.BandwidthLowest, null));
                bandwidth.Add(cover("Most Common", NodeValue.Integer(hertz.MaxBy(b => b.Value).Key, "Hz"), Explain.BandwidthMostCommon, null));
                bandwidth.Add(cover("Highest", NodeValue.Integer(hertz.Keys.Last(), "Hz"), Explain.BandwidthHighest, null));
            }
        }

        if (log.Recorder.ValueBandwidths.Count > 0)
        {
            SortedDictionary<int, long> hertz = log.Recorder.ValueBandwidths;
            lastCoefficient = statistics.Add(cover("Last Non-Zero Coefficient", null, Explain.StatLastCoefficient, Topics.CodedBandwidth));
            lastCoefficient.Add(cover("Lowest", NodeValue.Integer(hertz.Keys.First(), "Hz"), Explain.LastCoefficientLowest, null));
            lastCoefficient.Add(cover("Most Common", NodeValue.Integer(hertz.MaxBy(b => b.Value).Key, "Hz"), Explain.LastCoefficientMostCommon, null));
            lastCoefficient.Add(cover("Highest", NodeValue.Integer(hertz.Keys.Last(), "Hz"), Explain.LastCoefficientHighest, null));
        }

        if (tally.NonZero > 0)
        {
            statistics.Add(cover("Non-Zero Coefficients", NodeValue.Integer(tally.NonZero, "coefficients", "coefficient"), Explain.StatNonZero, Topics.ArithmeticCoding));
            if (fd > 0)
            {
                escapes = statistics.Add(cover("Escape-Coded Coefficients", Share(tally.Escapes, tally.NonZero, "coefficient"), Explain.StatEscapes, Topics.ArithmeticCoding));
            }
        }

        if (tally.Pairs > 0)
        {
            Node pairs = statistics.Add(cover("Channel Pairs", NodeValue.Integer(tally.Pairs, "elements", "element"), Explain.StatPairs, Topics.MidSide));
            if (tally.CommonWindow > 0)
            {
                pairs.Add(cover("Common Window", Share(tally.CommonWindow, tally.Pairs, "element"), Explain.StatCommonWindow, Topics.Windows));
                Node masks = pairs.Add(cover("Mid/Side Masks", NodeValue.Integer(tally.CommonWindow, "elements", "element"), Explain.StatMidSideMasks, Topics.MidSide));
                string[] maskNames = ["None (0)", "Per Band (1)", "All Bands (2)", "Complex Prediction (3)"];
                for (int m = 0; m < 4; m++)
                {
                    if (tally.MidSideMasks[m] > 0)
                    {
                        masks.Add(cover(maskNames[m], Share(tally.MidSideMasks[m], tally.CommonWindow, "element"), Explain.StatMidSideMask, null));
                    }
                }

                midSideBandsNode = pairs.Add(cover("Mid/Side Bands", Percent(tally.MidSideBands, tally.PairBands), Explain.StatMidSideBands, Topics.MidSide));
                if (tally.ComplexPredictionAvailable > 0)
                {
                    usac = usac with { ComplexBands = pairs.Add(cover("Complex Prediction Bands", Percent(tally.ComplexPredictionBands, tally.ComplexPredictionAvailable), Explain.StatComplexBands, Topics.ComplexPrediction)) };
                }
            }

            Category[] codings = CodingCategories.UsacStereoCodings;
            stereo = statistics.Add(cover("Stereo Coding", NodeValue.Integer(tally.Pairs, "channel pairs", "channel pair"), Explain.StatStereoCoding, Topics.MidSide));
            for (int code = 0; code < codings.Length; code++)
            {
                if (tally.StereoCodings[code] > 0)
                {
                    stereo.Add(cover(codings[code].Name, Share(tally.StereoCodings[code], tally.Pairs, "channel pair"), codings[code].Description, null));
                }
            }
        }

        Node? sbrFrameClassesNode = null;
        Node? sbrEnvelopesNode = null;
        Node? sbrNode = null;
        Node? sbrSizeNode = null;
        Node? sbrInverseNode = null;
        Node? sbrCouplingNode = null;
        Node? sbrDeltaNode = null;
        Node? sbrRangeNode = null;
        if (tally.UsacSbrFrames > 0 && setup.Usac is { } sbrSetup)
        {
            sbrNode = statistics.Add(cover("SBR", Share(tally.UsacSbrFrames, tally.Blocks, "frame"), Explain.StatSbr, Topics.Sbr));
            sbrNode.Add(cover("SBR Headers", NodeValue.Integer(tally.SbrHeaders, "headers", "header"), Explain.StatSbrHeaders, null));
            sbrFrameClassesNode = AddCategories(cover, sbrNode, "SBR Frame Classes", tally.UsacSbrFrameClasses, CodingCategories.SbrFrameClassesUsac, Explain.StatSbrFrameClasses, Topics.Sbr, "SBR channel");
            sbrEnvelopesNode = AddCategories(cover, sbrNode, "SBR Envelopes", tally.UsacSbrEnvelopes[1..], CodingCategories.SbrEnvelopesUsac, Explain.StatSbrEnvelopes, Topics.Sbr, "SBR channel");
            if (tally.UsacHarmonicAvailable > 0)
            {
                usac = usac with { Harmonic = sbrNode.Add(cover("Harmonic Transposer", Share(tally.UsacHarmonicFrames, tally.UsacHarmonicAvailable, "frame"), Explain.StatHarmonic, Topics.HarmonicTransposer)) };
            }

            if (tally.UsacPitchFrames > 0)
            {
                usac = usac with { Pitch = sbrNode.Add(cover("Transposer Pitch", NodeValue.Integer(tally.UsacPitchHighest, "bins", "bin"), Explain.StatPitch, Topics.HarmonicTransposer)) };
            }

            usac = usac with { Pvc = sbrNode.Add(cover("PVC", Share(tally.UsacPvcFrames, tally.UsacSbrFrames, "frame"), Explain.StatPvc, Topics.Pvc)) };
            if (tally.UsacInterTesEnvelopes > 0)
            {
                usac = usac with { InterTes = sbrNode.Add(cover("Inter-TES", Percent(tally.UsacInterTes, tally.UsacInterTesEnvelopes), Explain.StatInterTes, Topics.Sbr)) };
            }

            // MPEG-4 SBR's figures under the same names, over the frames' duration at the output rate.
            sbrSizeNode = AddSbrData(cover, sbrNode, tally, (double)sbrSetup.OutputFrameLength / sbrSetup.SbrSampleRate, bytes);
            (sbrInverseNode, sbrCouplingNode, sbrDeltaNode) = AddSbrChoices(cover, sbrNode, tally);
            if (tally.FirstHeader?.Bands is { } built)
            {
                sbrRangeNode = AddSbrRange(cover, sbrNode, built, sbrSetup.SbrSampleRate);
                AddPatches(cover, sbrRangeNode, Sbr.Tables(tally.FirstHeader, sbrSetup.SbrSampleRate, esbr: true, fourToOne: sbrSetup.SbrRatioIndex == 1).Tables, sbrSetup.SbrSampleRate);
            }
        }

        if (tally.UsacMpsFrames > 0)
        {
            Node mps = statistics.Add(cover("MPEG Surround", Share(tally.UsacMpsFrames, tally.Blocks, "frame"), Explain.StatMps, Topics.Mps212));
            mps.Add(cover("Phase Coding", Share(tally.UsacMpsPhase, tally.UsacMpsFrames, "frame"), Explain.StatMpsPhase, Topics.Mps212));
            usac = usac with { MpsSets = AddCategories(cover, mps, "MPEG Surround Parameter Sets", tally.UsacMpsParameterSets[1..], CodingCategories.MpsParameterSets, Explain.StatMpsSets, Topics.Mps212, "frame") };
        }

        usac = usac with { DrcGain = setup.Usac is { } usacSetup ? AddDrc(statistics, usacSetup, tally, cover, stated) : null };
        if (setup.Usac?.Layout.StreamId is { } streamId)
        {
            statistics.Add(cover("Stream ID", NodeValue.Integer(streamId), Explain.StatStreamId, Topics.Usac));
        }
        return new CodingNodes(windows, sizes, stereo, bandwidth)
        {
            Stated = stated,
            Shapes = shapesNode,
            MidSideBands = midSideBandsNode,
            Tns = tnsNode,
            Sbr = sbrNode,
            SbrFrameClasses = sbrFrameClassesNode,
            SbrEnvelopes = sbrEnvelopesNode,
            SbrDataSize = sbrSizeNode,
            SbrInverseFiltering = sbrInverseNode,
            SbrCoupling = sbrCouplingNode,
            SbrDelta = sbrDeltaNode,
            SbrRange = sbrRangeNode,
            LastCoefficient = lastCoefficient,
            Escapes = escapes,
            Usac = usac,
        };
    }

    // A node for a figure of the LPD core's TCX frames: its count, with the smallest, largest and mean value.
    private static Node AddFigure(Func<string, NodeValue?, string, string?, Node> cover, Node parent, string name, long count, string unit, string singular, long smallest, long largest, long sum, string valueUnit, string description, string topic)
    {
        Node node = parent.Add(cover(name, NodeValue.Integer(count, unit, singular), description, topic));
        node.Add(cover("Minimum", NodeValue.Integer(smallest, valueUnit), Explain.StatLpdSmallest, null));
        node.Add(cover("Maximum", NodeValue.Integer(largest, valueUnit), Explain.StatLpdLargest, null));
        node.Add(cover("Mean", NodeValue.Decimal(RoundHalfEven(sum * 100, count) / 100.0, 2, valueUnit), Explain.StatLpdMean, null));
        return node;
    }
}
