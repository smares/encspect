using Encspect.Core;

namespace Encspect.Formats.Aac;

internal sealed partial class BlockReader
{
    // UsacSbrData (Table 32; libxaac ixheaacd_sbr_read_header_data and the element readers): sbr_info and sbr_header where the unit carries them (an independent unit always does), whose
    // fields persist in the element's header, then the frame's data, which a skeleton cuts. The data has no length: it ends where its syntax does.
    private void UsacSbrData(ref AacBits bits, Node? parent, UsacElementLayout layout, int elementIndex, int channels)
    {
        Node? n = Scratch();
        int start = bits.Original;
        UsacSetup usac = _setup.Usac!;
        _hasSbr = true;

        try
        {
            bool info = true;
            bool headerPresent = true;
            if (!_usacIndependent)
            {
                info = UsacFlag(ref bits, n, "HasSbrInfo", Explain.UsacSbrInfoPresent, Topics.Sbr);
                headerPresent = info && UsacFlag(ref bits, n, "HasSbrHeader", Explain.UsacSbrHeaderPresent, Topics.Sbr);
            }

            SbrHeader header = _usacState!.Headers[elementIndex] ?? layout.DefaultHeader ?? new SbrHeader();
            bool changed = false;
            bool full = false;
            if (info)
            {
                header = header with
                {
                    AmpRes = UsacInt(ref bits, n, "Amplitude Resolution", 1, Explain.SbrAmpRes, Topics.Sbr),
                    XoverBand = UsacInt(ref bits, n, "Crossover Band", 4, Explain.SbrXoverBand, Topics.Sbr),
                    Preprocessing = UsacFlag(ref bits, n, "HasPreprocessing", Explain.UsacSbrPreprocessing, Topics.Sbr),
                    PvcMode = layout.Pvc ? UsacInt(ref bits, n, "PVC Mode", 2, Explain.UsacSbrPvcMode, Topics.Pvc) : 0,
                };
                changed = true;
            }

            if (headerPresent)
            {
                if (UsacFlag(ref bits, n, "UsesDefaultHeader", Explain.UsacSbrDefaultHeader, Topics.Sbr))
                {
                    SbrHeader fallback = layout.DefaultHeader ?? new SbrHeader();
                    header = header with
                    {
                        StartFrequency = fallback.StartFrequency,
                        StopFrequency = fallback.StopFrequency,
                        FrequencyScale = fallback.FrequencyScale,
                        AlterScale = fallback.AlterScale,
                        NoiseBands = fallback.NoiseBands,
                        LimiterBands = fallback.LimiterBands,
                        LimiterGains = fallback.LimiterGains,
                        InterpolatedFrequency = fallback.InterpolatedFrequency,
                        SmoothingMode = fallback.SmoothingMode,
                    };
                }
                else
                {
                    header = header with
                    {
                        StartFrequency = UsacInt(ref bits, n, "Start Frequency", 4, Explain.SbrStartFreq, Topics.Sbr),
                        StopFrequency = UsacInt(ref bits, n, "Stop Frequency", 4, Explain.SbrStopFreq, Topics.Sbr),
                    };
                    bool extra1 = UsacFlag(ref bits, n, "HasHeaderExtra1", Explain.SbrHeaderExtra1, Topics.Sbr);
                    bool extra2 = UsacFlag(ref bits, n, "HasHeaderExtra2", Explain.SbrHeaderExtra2, Topics.Sbr);
                    header = header with { FrequencyScale = 2, AlterScale = 1, NoiseBands = 2, LimiterBands = 2, LimiterGains = 2, InterpolatedFrequency = 1, SmoothingMode = 1 };
                    if (extra1)
                    {
                        header = header with
                        {
                            FrequencyScale = UsacInt(ref bits, n, "Frequency Scale", 2, Explain.SbrFreqScale, Topics.Sbr),
                            AlterScale = UsacInt(ref bits, n, "Alter Scale", 1, Explain.SbrAlterScale, Topics.Sbr),
                            NoiseBands = UsacInt(ref bits, n, "Noise Bands", 2, Explain.SbrNoiseBands, Topics.Sbr),
                        };
                    }

                    if (extra2)
                    {
                        header = header with
                        {
                            LimiterBands = UsacInt(ref bits, n, "Limiter Bands", 2, Explain.SbrLimiterBands, Topics.Sbr),
                            LimiterGains = UsacInt(ref bits, n, "Limiter Gains", 2, Explain.SbrLimiterGains, Topics.Sbr),
                            InterpolatedFrequency = UsacInt(ref bits, n, "Interpolated Frequency", 1, Explain.SbrInterpolFreq, Topics.Sbr),
                            SmoothingMode = UsacInt(ref bits, n, "Smoothing Mode", 1, Explain.SbrSmoothingMode, Topics.Sbr),
                        };
                    }
                }

                changed = true;
                full = true;
                if (_tally is not null)
                {
                    _tally.SbrHeaders++;
                }
            }

            if (changed)
            {
                (SbrBands? bands, string? error) = Sbr.Derive(header, usac.SbrSampleRate, esbr: true, fourToOne: usac.SbrRatioIndex == 1);
                header = header with { Bands = bands, BandError = error, FrameSlots = 16 };
                _usacState.Headers[elementIndex] = header;
            }

            if (header.Bands is null && !bits.IsSkeleton)
            {
                if (!changed && _tally is not null && _usacState!.Headers[elementIndex] is null)
                {
                    throw DependentWithoutContext();
                }

                throw new BlockError("aac.usac-sbr-header-invalid", $"holds an SBR header whose frequency tables cannot be built: {header.BandError ?? "no header was sent"} (start {header.StartFrequency}, stop {header.StopFrequency}, crossover {header.XoverBand}, scale {header.FrequencyScale}, noise bands {header.NoiseBands})", null);
            }

            int dataStart = bits.Original;
            int length;
            int pair = channels == 2 ? 1 : 0;
            Span<int> figures = stackalloc int[Sbr.Figures];
            if (bits.IsSkeleton)
            {
                length = Cut(ref bits, CutKind.Sbr);
            }
            else
            {
                Span<int> record = default;
                if (_store is not null && _usacIcs[0].Slot >= 0)
                {
                    record = _store.BeginSbr(_store.At(_usacIcs[0].Slot)[BlockRecord.Tag]);
                    if (!record.IsEmpty)
                    {
                        record[SbrRecord.ChannelSlot] = _usacIcs[0].Slot;
                        record[SbrRecord.Unit] = _usacUnit;
                        record[SbrRecord.Element] = elementIndex;
                        record[SbrRecord.HasHeader] = full ? SbrRecord.FullHeader : changed ? 1 : 0;
                    }
                }

                if (record.IsEmpty)
                {
                    // The walk without a store keeps no payload; one scratch serves every element of the walk.
                    record = _scratchSbr ??= new int[SbrRecord.Ps];
                    record.Clear();
                }

                string? problem = Sbr.ReadUsac(ref bits, header, pair == 1, layout.HarmonicSbr, layout.InterTes, _usacIndependent, figures, record);
                if (problem is not null)
                {
                    throw new BlockError("aac.usac-sbr-data-invalid", $"holds SBR data with {problem}", null);
                }

                length = bits.Original - dataStart;

                _cuts.Add(new BlockCut(CutKind.Sbr, dataStart, length, -1));
                if (_tally is not null)
                {
                    _tally.UsacSbr(figures, channels);
                    _recorder?.UsacSbr(figures, channels);
                    // The whole of the element's SBR data: its header, where it sends one, and UsacSbrData.
                    SbrSize(bits.Original - start);
                    SbrBands bands = header.Bands!.Value;
                    _recorder?.SbrEdges(Sbr.EdgeFrequency(bands.Kx, usac.SbrSampleRate), Sbr.EdgeFrequency(bands.K2, usac.SbrSampleRate));
                    _tally.FirstHeader ??= header;
                }
            }

            n?.Add(_where.Bits("SBR Data", dataStart, dataStart + length, NodeValue.Integer(length, "bits"), Explain.SbrData, Topics.Sbr));
            if (parent is not null)
            {
                Close(parent, n!, "SBR", start, bits.Original, Counts.Of(channels, "channel", "channels"), Explain.UsacSbrElement, Topics.Sbr);
            }
        }
        catch (Exception e) when (n is not null && e is BlockError or BlockOverrun)
        {
            throw Fail(e, parent, n, "SBR", start, bits, null, Explain.UsacSbrElement);
        }
    }

    // Mps212Data (Table 56): the frame's parameters after the SBR data of the pair element, which a skeleton cuts. The data has no length: it ends where its syntax does.
    private void UsacMps212Data(ref AacBits bits, Node? parent, UsacElementLayout layout, int elementIndex)
    {
        UsacMpsConfig config = layout.Mps ?? throw new System.Diagnostics.UnreachableException("A channel pair element with MPEG Surround data has no Mps212Config: the configuration reader builds one whenever stereoConfigIndex is above 0.");
        UsacSetup usac = _setup.Usac!;
        int start = bits.Original;
        int length;
        if (bits.IsSkeleton)
        {
            length = Cut(ref bits, CutKind.Payload);
        }
        else
        {

            var mps = new UsacMps.Config(config.ParameterBands, config.PhaseBands(layout.StereoConfigIndex > 1), config.HasHighRateMode, config.HasPhaseCoding, config.TemporalShaping, usac.OutputFrameLength / 64);
            Span<int> figures = stackalloc int[UsacMps.Figures];
            Span<int> record = default;
            if (_store is not null && _usacIcs[0].Slot >= 0)
            {
                record = _store.BeginMps(_store.At(_usacIcs[0].Slot)[BlockRecord.Tag]);
                if (!record.IsEmpty)
                {
                    record[MpsRecord.ChannelSlot] = _usacIcs[0].Slot;
                    record[MpsRecord.Unit] = _usacUnit;
                    record[MpsRecord.Element] = elementIndex;
                }
            }

            if (record.IsEmpty)
            {
                // The walk without a store keeps no frame; one scratch serves every element of the walk.
                record = _scratchMps ??= new int[MpsRecord.End];
                record.Clear();
            }

            string? problem = UsacMps.Read(ref bits, mps, _usacIndependent, figures, record);
            if (problem is not null)
            {
                throw new BlockError("aac.usac-mps-data-invalid", $"holds MPEG Surround data with {problem}", null);
            }

            record[MpsRecord.Valid] = 1;

            length = bits.Original - start;
            _cuts.Add(new BlockCut(CutKind.Payload, start, length, -1));
            if (_tally is not null)
            {
                _tally.UsacMpsFrame(figures);
                _recorder?.UsacMpsFrame(figures);
            }
        }

        parent?.Add(_where.Bits("MPEG Surround Data", start, start + length, NodeValue.Integer(length, "bits"), Explain.UsacMpsData, Topics.Mps212));
    }


    // lpd_channel_stream (ISO/IEC 23003-3 Table 35; libxaac ixheaacd_lpd_channel_stream): the ACELP core mode, lpd_mode (how the four quarters of the frame split into ACELP frames and
    // TCX frames of one, two or four quarters), the bass postfilter flag, core_mode_last and fac_data_present, then the frames, the LPC data and the closing FAC data.
    private void UsacLpdChannelStream(ref AacBits bits, Node? parent, int channel, UsacIcs ics)
    {
        Node? n = Scratch();
        int start = bits.Original;
        UsacSetup usac = _setup.Usac!;
        try
        {
            int acelpMode = UsacInt(ref bits, n, "ACELP Core Mode", 3, Explain.UsacAcelpCoreMode, Topics.Acelp);
            int at = bits.Original;
            int lpdMode = (int)bits.Read(5);
            Span<int> mod = stackalloc int[4];
            if (lpdMode > 25)
            {
                Field(n, "LPD Mode", at, bits.Original, $"{lpdMode} (reserved)", Explain.UsacLpdMode, Topics.Lpd);
                throw new BlockError("aac.usac-lpd-mode-reserved", "has a reserved lpd_mode", null);
            }

            LpdModeParts(lpdMode, mod);
            Field(n, "LPD Mode", at, bits.Original, $"{lpdMode} ({LpdModeText(mod)})", Explain.UsacLpdMode, Topics.Lpd);
            Span<int> header = UsacSlot(ics, BlockRecord.LpdHeader, BlockRecord.Stride - BlockRecord.LpdHeader);
            Span<int> lpcSets = UsacSlot(ics, BlockRecord.LpcSets, 5 * BlockRecord.LpcSet);
            Span<int> stored = UsacSlot(ics, BlockRecord.Spectrum, 1024);
            if (!header.IsEmpty)
            {
                header[BlockRecord.LpdAcelpMode - BlockRecord.LpdHeader] = acelpMode;
                header[BlockRecord.LpdMode - BlockRecord.LpdHeader] = lpdMode;
                for (int i = 0; i < 4; i++)
                {
                    header[BlockRecord.LpdParts - BlockRecord.LpdHeader + i] = mod[i];
                }
            }

            var figures = new LpdFigures(acelpMode);
            bool bassPostfilter = UsacFlag(ref bits, n, "HasBassPostfilterControl", Explain.UsacBassPostfilter, Topics.BassPostfilter);
            at = bits.Original;
            bool coreModeLast = bits.ReadBit();
            Field(n, "Previous Core", at, at + 1, coreModeLast ? "1 (LPD)" : "0 (FD)", Explain.UsacCoreModeLast, Topics.Lpd);
            bool facPresent = UsacFlag(ref bits, n, "HasFacData", Explain.UsacFacPresent, Topics.Fac);
            bool firstLpd = !coreModeLast;
            if (!header.IsEmpty)
            {
                header[BlockRecord.LpdBassPostfilter - BlockRecord.LpdHeader] = bassPostfilter ? 1 : 0;
                header[BlockRecord.LpdCoreModeLast - BlockRecord.LpdHeader] = coreModeLast ? 1 : 0;
                header[BlockRecord.LpdFacPresent - BlockRecord.LpdHeader] = facPresent ? 1 : 0;
                header[BlockRecord.LpdIsFirst - BlockRecord.LpdHeader] = firstLpd ? 1 : 0;
                header[BlockRecord.FacPresent - BlockRecord.LpdHeader] = 0;
            }
            int tcxAt = 0;
            UsacArithmetic.State state = _usacState!.Arith[channel];
            bool firstTcx = true;
            bool arithReset = false;
            long nonZero = 0;
            int lastLine = 0;
            int lastHertzLines = 1;
            int previousMode = 0;
            int k = 0;
            int quarter = usac.CoreFrameLength / 4;
            int subframes = Math.Max(1, usac.CoreFrameLength / 256);
            while (k < 4)
            {

                if (k == 0)
                {
                    if (coreModeLast && facPresent)
                    {
                        UsacFacData(ref bits, n, quarter / 2, false, UsacSlot(ics, BlockRecord.LpdFac + (k * BlockRecord.FacStride), BlockRecord.FacStride));
                    }
                }
                else if ((previousMode == 0 && mod[k] > 0) || (previousMode > 0 && mod[k] == 0))
                {
                    UsacFacData(ref bits, n, quarter / 2, false, UsacSlot(ics, BlockRecord.LpdFac + (k * BlockRecord.FacStride), BlockRecord.FacStride));
                }

                if (mod[k] == 0)
                {
                    int frameStart = bits.Original;
                    int length;
                    if (bits.IsSkeleton)
                    {
                        length = Cut(ref bits, CutKind.Lpd);
                    }
                    else
                    {
                        UsacAcelpFrame(ref bits, acelpMode, subframes, usac.CoreSampleRate, ref figures, header.IsEmpty ? default : UsacSlot(ics, BlockRecord.LpdAcelp + (k * BlockRecord.AcelpFrameInts), BlockRecord.AcelpFrameInts));
                        length = bits.Original - frameStart;
                        _cuts.Add(new BlockCut(CutKind.Lpd, frameStart, length, -1));
                    }

                    n?.Add(_where.Bits("ACELP Frame", frameStart, frameStart + length, NodeValue.Integer(length, "bits"), Explain.UsacAcelpFrame, Topics.Acelp));
                    previousMode = 0;
                    k++;
                }
                else
                {
                    int frameStart = bits.Original;
                    Node? t = Scratch();
                    int noiseFactor = UsacInt(ref bits, t, "Noise Factor", 3, Explain.UsacTcxNoiseFactor, Topics.Lpd);
                    int globalGain = UsacInt(ref bits, t, "Global Gain", 7, Explain.GlobalGain, Topics.Lpd);
                    figures.AddTcx(noiseFactor, globalGain);
                    int lines = quarter << (mod[k] - 1);
                    if (!header.IsEmpty)
                    {
                        header[BlockRecord.LpdNoiseFactor - BlockRecord.LpdHeader + k] = noiseFactor;
                        header[BlockRecord.LpdGlobalGain - BlockRecord.LpdHeader + k] = globalGain;
                        header[BlockRecord.LpdLines - BlockRecord.LpdHeader + k] = lines;
                    }
                    if (firstTcx)
                    {
                        arithReset = _usacIndependent;
                        if (!_usacIndependent)
                        {
                            arithReset = UsacFlag(ref bits, t, "HasArithmeticReset", Explain.UsacArithReset, Topics.ArithmeticCoding);
                        }

                        if (!header.IsEmpty)
                        {
                            header[BlockRecord.LpdArithmeticReset - BlockRecord.LpdHeader] = arithReset ? 1 : 0;
                        }
                    }

                    int spectrumStart = bits.Original;
                    int spectrumLength;
                    if (bits.IsSkeleton)
                    {
                        spectrumLength = Cut(ref bits, CutKind.Spectral);
                    }
                    else
                    {
                        UsacContext(channel, firstTcx && arithReset);
                        UsacArithmetic.MapContext(state, lines, firstTcx && arithReset);
                        UsacArithmetic.Result result = UsacArithmetic.Decode(ref bits, state, lines / 2, lines / 2, stored.IsEmpty ? [] : stored.Slice(tcxAt, lines));
                        tcxAt += lines;
                        spectrumLength = bits.Original - spectrumStart;
                        _cuts.Add(new BlockCut(CutKind.Spectral, spectrumStart, spectrumLength, -1));
                        nonZero += result.NonZero;
                        if ((long)result.LastLine * lastHertzLines > (long)lastLine * lines)
                        {
                            lastLine = result.LastLine;
                            lastHertzLines = lines;
                        }
                    }

                    t?.Add(_where.Bits("Spectral Data", spectrumStart, spectrumStart + spectrumLength, NodeValue.Integer(spectrumLength, "bits"), Explain.UsacSpectralData, Topics.ArithmeticCoding));
                    if (n is not null)
                    {
                        Close(n, t!, "TCX Frame", frameStart, spectrumStart + spectrumLength, Counts.Of(lines, "line", "lines"), Explain.UsacTcxFrame, Topics.Lpd);
                    }

                    previousMode = mod[k];
                    k += 1 << (mod[k] - 1);
                    firstTcx = false;
                }
            }

            int lpcStart = bits.Original;
            int lpcLength;
            if (bits.IsSkeleton)
            {
                lpcLength = Cut(ref bits, CutKind.Lpd);
            }
            else
            {
                UsacLpcData(ref bits, firstLpd, mod[0], mod[2], lpcSets, ref figures);
                lpcLength = bits.Original - lpcStart;
                _cuts.Add(new BlockCut(CutKind.Lpd, lpcStart, lpcLength, -1));
            }

            n?.Add(_where.Bits("LPC Data", lpcStart, lpcStart + lpcLength, NodeValue.Integer(lpcLength, "bits"), Explain.UsacLpcData, Topics.Lpd));
            if (!coreModeLast && facPresent)
            {
                at = bits.Original;
                bool shortFac = bits.ReadBit();
                Field(n, "HasShortFac", at, at + 1, NodeValue.Boolean(shortFac), Explain.UsacShortFac, Topics.Fac);
                int window = _usacState!.Windows[channel];
                // One finding a unit, whichever of its channel streams state it.
                if (window >= 0 && shortFac != (window == 2) && !_soft.Exists(finding => finding.Code == "aac.usac-short-fac-differs"))
                {
                    Soft("aac.usac-short-fac-differs", "a linear prediction frame whose short_fac_flag does not match the window of the frame before (ISO/IEC 23003-3 8.3.5.2 asks for 1 after eight short windows and 0 after any other)", at, at + 1, "HasShortFac");
                }

                if (!header.IsEmpty)
                {
                    header[BlockRecord.FacPresent - BlockRecord.LpdHeader] = 1;
                    header[BlockRecord.FacShort - BlockRecord.LpdHeader] = shortFac ? 1 : 0;
                }

                UsacFacData(ref bits, n, shortFac ? usac.CoreFrameLength / 16 : usac.CoreFrameLength / 8, true, UsacSlot(ics, BlockRecord.FacGain, 129));
            }

            _usacState!.Windows[channel] = -1;
            if (_tally is not null)
            {
                _tally.ChannelStreams++;
                _tally.CoreModes[1]++;
                _tally.LpdModes[lpdMode]++;
                _tally.NonZero += nonZero;
                _recorder?.UsacStream(1, false);
                _recorder?.Lpd(lpdMode, lastLine, lastHertzLines, nonZero);
                _tally.Lpd(in figures);
                _recorder?.LpdFigures(in figures);
            }

            if (parent is not null)
            {
                Close(parent, n!, "LPD Channel Stream", start, bits.Original, LpdModeText(mod), Explain.UsacLpdChannelStream, Topics.Lpd);
            }
        }
        catch (Exception e) when (n is not null && e is BlockError or BlockOverrun)
        {
            throw Fail(e, parent, n, "LPD Channel Stream", start, bits, null, Explain.UsacLpdChannelStream);
        }
    }

    // The name of an lpd_mode: its frames in order, A for ACELP and the TCX frames by their lines (T256, T512, T1024 for a core frame of 1,024 lines).
    internal static string LpdModeName(int mode)
    {
        Span<int> parts = stackalloc int[4];
        LpdModeParts(mode, parts);
        return LpdModeText(parts);
    }

    // The group of an lpd_mode: 0 for ACELP frames only, 1 for TCX frames only, 2 for both.
    internal static byte LpdFrameType(int mode)
    {
        Span<int> parts = stackalloc int[4];
        LpdModeParts(mode, parts);
        bool acelp = false;
        bool tcx = false;
        for (int k = 0; k < 4; k++)
        {
            acelp |= parts[k] == 0;
            tcx |= parts[k] != 0;
        }

        return acelp && tcx ? (byte)2 : tcx ? (byte)1 : (byte)0;
    }

    // The four parts of a frame from lpd_mode: 0 for an ACELP frame of a quarter, 1 for a TCX frame of a quarter, 2 for one of two quarters, 3 for one of the four.
    private static void LpdModeParts(int lpdMode, Span<int> mod)
    {
        if (lpdMode == 25)
        {
            mod.Fill(3);
        }
        else if (lpdMode == 24)
        {
            mod.Fill(2);
        }
        else if (lpdMode >= 20)
        {
            mod[0] = lpdMode & 1;
            mod[1] = (lpdMode >> 1) & 1;
            mod[2] = mod[3] = 2;
        }
        else if (lpdMode >= 16)
        {
            mod[0] = mod[1] = 2;
            mod[2] = lpdMode & 1;
            mod[3] = (lpdMode >> 1) & 1;
        }
        else
        {
            mod[0] = lpdMode & 1;
            mod[1] = (lpdMode >> 1) & 1;
            mod[2] = (lpdMode >> 2) & 1;
            mod[3] = (lpdMode >> 3) & 1;
        }
    }

    internal static string LpdModeText(ReadOnlySpan<int> mod)
    {
        var parts = new List<string>(4);
        for (int k = 0; k < 4;)
        {
            if (mod[k] == 0)
            {
                parts.Add("ACELP");
                k++;
            }
            else
            {
                parts.Add($"TCX{256 << (mod[k] - 1)}");
                k += 1 << (mod[k] - 1);
            }
        }

        return string.Join(" + ", parts);
    }

    // The bits of each of the four algebraic codebook indexes by acelp_core_mode (ixheaacd_num_bites_celp_coding); mode 5 is coded as four of 2 bits and four of 14 bits.
    private static readonly int[][] AcelpIndexWidths = [[5, 5, 5, 5], [9, 9, 5, 5], [9, 9, 9, 9], [13, 13, 9, 9], [13, 13, 13, 13], [2, 2, 2, 2], [1, 5, 1, 5], [1, 5, 5, 5]];

    // acelp_coding (Table 40 of the 2020 edition) for a frame of subframes subframes of 64 samples: the mean energy, then per subframe the adaptive codebook index (9 bits in the first, and in the third of four, else 6),
    // the long-term filter flag, the algebraic codebook indexes and the gain. The values go to frame (the record's AcelpFrameInts ints) where it is not empty.
    internal static void UsacAcelpFrame(ref AacBits bits, int acelpMode, int subframes, int coreRate, ref LpdFigures figures, Span<int> frame)
    {
        int energy = (int)bits.Read(2);
        if (!frame.IsEmpty)
        {
            frame.Clear();
            frame[0] = energy;
        }

        int[] widths = AcelpIndexWidths[acelpMode];
        Span<int> indexes = stackalloc int[8];

        // The bounds of the pitch quantizer (7.14.5.1) for the rate the ACELP coder runs at, and the lag of the last subframe with a 9-bit index.
        AcelpPitchBounds(coreRate, out int pitchMin, out int pitchFr2, out int pitchMax);
        int previous = pitchMin + 8;
        for (int sfr = 0; sfr < subframes; sfr++)
        {
            bool isAbsolute = sfr == 0 || (subframes == 4 && sfr == 2);
            int acb = (int)bits.Read(isAbsolute ? 9 : 6);
            int whole = AcelpLag(acb, isAbsolute, previous, pitchMin, pitchFr2, pitchMax, out int quarters);
            previous = isAbsolute ? whole : previous;
            figures.AddLag(quarters);
            int ltp = bits.ReadBit() ? 1 : 0;
            indexes.Clear();
            for (int i = 0; i < 4; i++)
            {
                indexes[i] = (int)bits.Read(widths[i]);
            }

            if (acelpMode == 5)
            {
                for (int i = 4; i < 8; i++)
                {
                    indexes[i] = (int)bits.Read(14);
                }
            }

            int gain = (int)bits.Read(7);
            if (!frame.IsEmpty)
            {
                Span<int> sub = frame.Slice(1 + (sfr * BlockRecord.AcelpSubframeInts), BlockRecord.AcelpSubframeInts);
                sub[0] = acb;
                sub[1] = ltp;
                sub[2] = gain;
                indexes.CopyTo(sub.Slice(3));
            }
        }
    }

    // The bounds of the pitch quantizer for the rate the ACELP coder runs at (7.14.5.1): TMIN = round(34 Fs / 12800), TFR2 = 162 - TMIN and TMAX = 27 + 6 TMIN.
    internal static void AcelpPitchBounds(int coreRate, out int pitchMin, out int pitchFr2, out int pitchMax)
    {
        pitchMin = (int)((((long)coreRate * 34) + 6400) / 12800);
        pitchFr2 = 162 - pitchMin;
        pitchMax = 27 + (6 * pitchMin);
    }

    // The longest lag the decoder's buffers hold, TMAX at 96 kHz, the highest rate Table 72 names (the escape of usacSamplingFrequency allows any rate; above about 95.8 kHz a lag past it is clamped as
    // the decoder clamps it, keeping its fraction, and the anchor of a 6-bit index stays the unclamped lag in both).
    internal const int MaxAcelpLag = 1557;

    // The lag of a subframe in quarters of a sample from its acb_index (7.14.5.1): a 9-bit index in segments of quarter, half and whole samples, a 6-bit one in quarters from 8 below the
    // whole lag of the last subframe with a 9-bit index (7.14.5.1 says the previous subframe; the two differ at the third subframe of a core frame of 768 lines, where the conformance streams follow
    // this reading, docs/design/usac.md), which is kept within TMIN + 8 and TMAX - 7. The lag is the coded one, as the decoder takes it, clamped to MaxAcelpLag with its fraction. Returns the whole lag before that clamp, which the next 6-bit index anchors on as the decoder's does.
    internal static int AcelpLag(int index, bool isAbsolute, int previous, int pitchMin, int pitchFr2, int pitchMax, out int quarters)
    {
        const int pitchFr1 = 160;
        if (!isAbsolute)
        {
            int low = Math.Clamp(previous, pitchMin + 8, pitchMax - 7) - 8;
            quarters = (low * 4) + index;
        }
        else
        {
            int quarterSegment = (pitchFr2 - pitchMin) * 4;
            int halfSegment = (pitchFr1 - pitchFr2) * 2;
            quarters = index < quarterSegment ? (pitchMin * 4) + index
                : index < quarterSegment + halfSegment ? (pitchFr2 * 4) + ((index - quarterSegment) * 2)
                : (index - quarterSegment - halfSegment + pitchFr1) * 4;
        }

        int whole = quarters / 4;
        if (whole > MaxAcelpLag)
        {
            quarters = (MaxAcelpLag * 4) + (quarters % 4);
        }

        return whole;
    }

    // lpc_data (Table 35): the LPC filters of the frame as vector quantizer indexes, each a mode, an 8-bit first stage index or a refinement (ixheaacd_lpc_data). The sets are stored in the
    // order lpc0 to lpc4 (the record's LpcSet ints each: present, mode, first stage index, the 16 values of the refinement) where sets is not empty.
    private static void UsacLpcData(ref AacBits bits, bool firstLpd, int mod0, int mod2, Span<int> sets, ref LpdFigures figures)
    {
        int nkMode = 0;
        LpcMode(ref bits, 4, ref nkMode);
        LpcSetData(ref bits, sets, 4, 0, true, true, nkMode);
        if (firstLpd)
        {
            int mode = LpcMode(ref bits, 0, ref nkMode);
            figures.AddLpc(CodingCategories.LpcQuantizerOf(0, mode));
            LpcSetData(ref bits, sets, 0, mode, mode == 0, true, nkMode);
        }

        if (mod0 < 3)
        {
            int mode = LpcMode(ref bits, 2, ref nkMode);
            figures.AddLpc(CodingCategories.LpcQuantizerOf(2, mode));
            LpcSetData(ref bits, sets, 2, mode, mode == 0, true, nkMode);
        }

        if (mod0 < 2)
        {
            int mode = LpcMode(ref bits, 1, ref nkMode);
            figures.AddLpc(CodingCategories.LpcQuantizerOf(1, mode));
            LpcSetData(ref bits, sets, 1, mode, mode == 0, mode != 1, nkMode);
        }

        if (mod2 < 2)
        {
            int mode = LpcMode(ref bits, 3, ref nkMode);
            figures.AddLpc(CodingCategories.LpcQuantizerOf(3, mode));
            LpcSetData(ref bits, sets, 3, mode, mode == 0, true, nkMode);
        }
    }

    private static void LpcSetData(ref AacBits bits, Span<int> sets, int set, int mode, bool hasIndex, bool hasRefinement, int nkMode)
    {
        Span<int> record = sets.IsEmpty ? default : sets.Slice(set * BlockRecord.LpcSet, BlockRecord.LpcSet);
        if (!record.IsEmpty)
        {
            record[0] = 1;
            record[1] = mode;
        }

        int index = hasIndex ? (int)bits.Read(8) : 0;
        if (!record.IsEmpty)
        {
            record[2] = index;
        }

        if (hasRefinement)
        {
            LpcIndexes(ref bits, nkMode, record.IsEmpty ? default : record.Slice(4, 16));
        }
    }

    // get_mode_lpc: which of the quantizer modes the LPC filter of a set uses, and the mode of its refinement indexes.
    private static int LpcMode(ref AacBits bits, int set, ref int nkMode)
    {
        int mode = 0;
        switch (set)
        {
            case 0 or 2:
                mode = bits.ReadBit() ? 1 : 0;
                if (mode == 1)
                {
                    nkMode = 3;
                }

                break;
            case 1:
                if (!bits.ReadBit())
                {
                    mode = nkMode = 2;
                }
                else if (!bits.ReadBit())
                {
                    mode = nkMode = 0;
                }
                else
                {
                    mode = nkMode = 1;
                }

                break;
            case 3:
                if (!bits.ReadBit())
                {
                    mode = nkMode = 1;
                }
                else if (!bits.ReadBit())
                {
                    mode = nkMode = 0;
                }
                else
                {
                    mode = bits.ReadBit() ? 3 : 2;
                    nkMode = 2;
                }

                break;
        }

        return mode;
    }

    // code_book_indices: the two quantizer numbers (qn_data) and, for each that is above 0, the codebook index of 4 * n bits and the 8 extension values of nk bits, decoded to 2 x 8 values.
    private static void LpcIndexes(ref AacBits bits, int nkMode, Span<int> values)
    {
        Span<int> qn = stackalloc int[2];
        switch (nkMode)
        {
            case 1:
                for (int k = 0; k < 2; k++)
                {
                    while (bits.ReadBit())
                    {
                        qn[k]++;
                        if (qn[k] > 64)
                        {
                            throw new BlockOverrun();
                        }
                    }

                    if (qn[k] > 0)
                    {
                        qn[k]++;
                    }
                }

                break;
            default:
                for (int k = 0; k < 2; k++)
                {
                    qn[k] = 2 + (int)bits.Read(2);
                }

                for (int k = 0; k < 2; k++)
                {
                    if (qn[k] <= 4)
                    {
                        continue;
                    }

                    int extension = 0;
                    while (bits.ReadBit())
                    {
                        extension++;
                        if (extension > 64)
                        {
                            throw new BlockOverrun();
                        }
                    }

                    if (nkMode == 2)
                    {
                        qn[k] = extension > 0 ? extension + 4 : 0;
                    }
                    else
                    {
                        qn[k] = extension switch { 0 => 5, 1 => 6, 2 => 0, _ => extension + 4 };
                    }
                }

                break;
        }

        Span<int> kv = stackalloc int[8];
        Span<int> vector = stackalloc int[8];
        for (int k = 0; k < 2; k++)
        {
            vector.Clear();
            if (qn[k] > 0)
            {
                int nk = 0;
                int n = qn[k];
                if (qn[k] > 4)
                {
                    nk = (qn[k] - 3) / 2;
                    n = qn[k] - (nk * 2);
                }

                int index = (int)bits.Read(4 * n);
                for (int i = 0; i < 8; i++)
                {
                    kv[i] = (int)bits.Read(nk);
                }

                UsacAvq.Decode(qn[k], index, kv, vector);
            }

            if (!values.IsEmpty)
            {
                vector.CopyTo(values.Slice(k * 8, 8));
            }
        }
    }

    private static BlockError UnreadableConfiguration() =>
        new("aac.usac-units-not-read", "holds an audio pre-roll element whose UsacConfig the walk cannot read (it lists no element, or more channel streams than the walk takes), and the decoder is rebuilt with it, so this unit and those after it are not read", null, toEnd: true) { Element = "access unit" };

    // A channel stream's first spectrum after a gap needs the coder's context of the unit before it, unless the unit resets it.
    private void UsacContext(int channel, bool reset)
    {
        bool[] stale = _usacState!.Stale;
        if (channel < stale.Length && stale[channel])
        {
            if (!reset)
            {
                throw DependentWithoutContext();
            }

            stale[channel] = false;
        }
    }

    private static BlockError DependentWithoutContext() =>
        new("aac.usac-dependent-without-context", "is not independent but follows no unit that gives it the arithmetic coder's context", null, toEnd: true) { Element = "access unit" };

    // The audio pre-roll element that opens a unit, read ahead (libxaac ixheaacd_audio_preroll_parsing and the loop of ixheaacd_dec_main): its UsacConfig is compared with the active one
    // (UsacLayout.ComparedBits: the stream's at first, then the last one taken), and one that differs, or one before any unit has been read, rebuilds the decoder with it. The unit is then
    // read from its start with that configuration, the pre-roll units first and the unit after them with the state they leave.
    private void UsacPreRollScan(ref AacBits bits)
    {
        if (bits.Remaining < 3 + 8 + 4)
        {
            return;
        }

        bits.Skip(1);
        if (!bits.ReadBit() || bits.ReadBit())
        {
            return;
        }

        long length = bits.Read(8);
        if (length == 255)
        {
            length += (long)bits.Read(16) - 2;
        }

        if (length * 8 > bits.Remaining)
        {
            return;
        }

        // The element's own fragmentation bits lie before the payload (UsacExtensionElement).
        if (length > 0 && _setup.Usac!.Elements[0].Fragmented)
        {
            bits.Skip(2);
        }

        int payloadEnd = bits.Original + (int)(length * 8);
        int configLength = 0;
        int value = (int)bits.Read(4);
        configLength = value;
        if (value == 15)
        {
            int more = (int)bits.Read(4);
            configLength += more;
            if (more == 15)
            {
                configLength += (int)bits.Read(8);
            }
        }

        if (configLength == 0 || bits.Original + (configLength * 8) > payloadEnd)
        {
            return;
        }

        int configStart = bits.Original;
        byte[] config = new byte[configLength];
        for (int i = 0; i < configLength; i++)
        {
            config[i] = (byte)bits.Read(8);
        }

        _isConfigUnknown &= IsFailedUnit;
        _statesConfig = !IsFailedUnit;
        if (_prerollConfig is not null && config.AsSpan().SequenceEqual(_prerollConfig))
        {
            return;
        }

        byte[]? lastConfig = _prerollConfig;
        _prerollConfig = config;
        UsacLayout? layout = AudioSpecificConfig.ParseUsacConfig(new MappedBytes(config, 0), (_, _, _, _) => { });
        if (layout is null)
        {
            _isConfigUnknown |= IsFailedUnit;
            return;
        }

        // ISO/IEC 23003-3 6.1.15.2: a new configuration is compared with the active one in all its bits up to and including the stream ID extension. What follows it (loudness
        // data) need not be compared; where only that differs the decoder is rebuilt too, as libxaac, FDK AAC and FAAC 3.2's decoder do, but from no unit that fails its checksum.
        UsacLayout active = _activeUsacLayout ?? _setup.Usac!.Layout;
        bool changed = !layout.ComparedBits.AsSpan().SequenceEqual(active.ComparedBits);
        bool differs = changed || (!IsFailedUnit && !layout.AllBits.AsSpan().SequenceEqual(active.AllBits));
        // No other configuration is taken from a unit that fails its checksum: the units after it would be read with the damage's syntax. Nothing tells a damaged one from a real change,
        // so the configuration is unknown from here on.
        if (changed && IsFailedUnit)
        {
            _isConfigUnknown = true;
            _prerollConfig = lastConfig;
            return;
        }

        // A configuration that has not changed rebuilds nothing but at the start of decoding, so it cannot fail a running stream either.
        StreamSetup? next = (!differs && !_usacFirstUnit) || layout.Equals(_setup.Usac!.Layout) ? _setup : _setup.WithUsacLayout(layout);
        if (changed)
        {
            bool idAlone = DiffersInStreamIdOnly(active.ComparedBits, layout.ComparedBits, layout.StreamIdBit);
            Soft("aac.usac-preroll-config-differs", "an audio pre-roll element whose UsacConfig differs from the one the stream is read with", configStart, bits.Original, null,
                alone: idAlone ? "an audio pre-roll element whose UsacConfig differs in its stream ID alone from the one the stream is read with" : null,
                ofFirst: idAlone ? "in its stream ID alone" : null);
        }

        if (next is null)
        {
            _usacUnreadable = true;
            return;
        }

        // ISO/IEC 23003-3 6.1.15.2 and 7.18.3.3: a decoder that is already running skips the pre-roll where the configuration has not changed, also the first pre-roll element the stream
        // holds. Before an access unit has been read, as at the start of the stream, it primes the decoder. The layouts only choose the setup: they leave out the stream ID and more.
        if (!_usacFirstUnit && !differs)
        {
            return;
        }

        _keepsOutput = KeepsOutput(active, layout);
        _activeUsacLayout = layout;

        _setup = next;
        _usacState = null;
        _prerollSwitch = true;
    }

    // Whether a decoder goes on with the same output after the change: the sampling rate, the frame lengths (coreSbrFrameLengthIndex) and the channel elements. Where one of them
    // changes there is nothing to crossfade with (ISO/IEC 23003-3 7.18.3.3 names no case; B.26.6 asks for one output rate in an adaptation set).
    private static bool KeepsOutput(UsacLayout from, UsacLayout to) =>
        from.SampleRate == to.SampleRate && from.CoreSbrFrameLengthIndex == to.CoreSbrFrameLengthIndex
        && from.Elements.Where(static e => e.Kind != "EXT").Select(static e => (e.Kind, e.StereoConfigIndex))
            .SequenceEqual(to.Elements.Where(static e => e.Kind != "EXT").Select(static e => (e.Kind, e.StereoConfigIndex)));

    // Whether two compared configurations (UsacLayout.ComparedBits) differ in the 16 bits of the streamIdentifier alone.
    private static bool DiffersInStreamIdOnly(byte[] active, byte[] read, int idBit)
    {
        if (idBit < 0 || active.Length != read.Length)
        {
            return false;
        }

        for (int i = 0; i < read.Length; i++)
        {
            int difference = active[i] ^ read[i];
            for (int b = 0; difference != 0 && b < 8; b++)
            {
                // The first four bytes are the number of bits.
                int at = ((i - 4) * 8) + b;
                if ((difference & (0x80 >> b)) != 0 && (i < 4 || at < idBit || at >= idBit + 16))
                {
                    return false;
                }
            }
        }

        return true;
    }

    // AudioPreRoll (ISO/IEC 23003-3 Table 71; libxaac ixheaacd_audio_preroll_parsing): a UsacConfig, the crossfade flag, and access units that rebuild the decoder's state where playback
    // starts. Its access units are read after the configuration's own, each as an access unit of its own with a context of its own, and are not counted.
    private void UsacAudioPreRoll(ref AacBits bits, Node? parent, int length)
    {
        Node? n = Scratch();
        int start = bits.Original;
        int end = start + (length * 8);
        UsacSetup usac = _setup.Usac!;
        int configLength = UsacEscaped(ref bits, n, "Configuration Length", Explain.UsacPreRollConfigLength, 4, 4, 8);
        if (bits.Original + (configLength * 8) > end)
        {
            throw new BlockError("aac.usac-preroll-invalid", "has a pre-roll configuration longer than its payload", null);
        }

        int configStart = bits.Original;
        UsacLayout? layout = null;
        if (configLength > 0)
        {
            byte[] config = new byte[configLength];
            for (int i = 0; i < configLength; i++)
            {
                config[i] = (byte)bits.Read(8);
            }

            layout = AudioSpecificConfig.ParseUsacConfig(new MappedBytes(config, 0), (_, _, _, _) => { });
            string text = layout is null ? "unreadable" : $"{Counts.Number(layout.SampleRate)} Hz, {Counts.Of(layout.Elements.Count, "element", "elements")}";
            Field(n, "Pre-Roll Configuration", configStart, bits.Original, text, Explain.UsacPreRollConfig, Topics.PreRoll);
            if (layout is null)
            {
                Soft("aac.usac-preroll-config-invalid", "an audio pre-roll element whose UsacConfig cannot be read", configStart, bits.Original, null);
            }
        }

        _hasCrossfade = UsacFlag(ref bits, n, "HasCrossfade", Explain.UsacPreRollCrossfade, Topics.PreRoll);
        UsacInt(ref bits, n, "Reserved", 1, Explain.UsacPreRollReserved);
        int units = UsacEscaped(ref bits, n, "Pre-Roll Access Units", Explain.UsacPreRollCount, 2, 4, 0);
        if (_tally is not null)
        {
            _tally.PreRollUnits++;
            _tally.PreRollFrames += units;
            _recorder?.UsacUnit(_usacIndependent, true);
        }

        // Where the decoder is rebuilt, the pre-roll units are read with the state the unit after them continues.
        UsacState preRollState = _prerollSwitch ? _usacState! : new UsacState(usac);
        for (int i = 0; i < units; i++)
        {
            int lengthAt = bits.Original;
            int unitLength = UsacEscaped(ref bits, null, "Length", string.Empty, 16, 16, 0);
            int unitStart = bits.Original;
            int unitEnd = unitStart + (unitLength * 8);
            if (unitEnd > end)
            {
                throw new BlockError("aac.usac-preroll-invalid", "has a pre-roll access unit longer than its payload", null);
            }

            Node? u = Scratch();
            if (u is not null)
            {
                u.Add(_where.Bits("Length", lengthAt, unitStart, NodeValue.Integer(unitLength, "bytes", "byte"), Explain.UsacPreRollUnitLength));
            }

            if (i == 0 && _tally is not null && bits.Peek(1) == 0)
            {
                Soft("aac.usac-preroll-dependent", "an audio pre-roll element whose first access unit is not independent (usacIndependencyFlag 0, where ISO/IEC 23003-3 7.18.2 asks for 1)", unitStart, unitStart + 1, null);
            }

            _usacUnit = i + 1;
            UsacNestedUnit(ref bits, u, unitStart, unitEnd, preRollState);
            _usacUnit = 0;
            if (parentOf(n) is { } holder)
            {
                Close(holder, u!, "Pre-Roll Access Unit", lengthAt, unitEnd, NodeValue.Integer(unitLength, "bytes", "byte"), Explain.UsacPreRollUnit, Topics.PreRoll);
            }
        }

        // The decoder reads the bits of the record's first slot, which a pre-roll unit before the broken one may have begun.
        for (int slot = 0; _isPreRollLost && slot < (_store?.Slots ?? 0); slot++)
        {
            _store!.At(slot)[BlockRecord.UsacRebuild] |= BlockRecord.UsacPreRollLost;
        }

        if (_prerollSwitch && units > 0)
        {
            _usacFirstUnit = false;
        }

        if (parent is not null)
        {
            Close(parent, n!, "Audio Pre-Roll", start, bits.Original, Counts.Of(units, "access unit", "access units"), Explain.UsacPreRoll, Topics.PreRoll);
        }

        static Node? parentOf(Node? scratch) => scratch;
    }

    // The access unit of a pre-roll element in [start, end) of the unit's bits, read with the state of a decoder that starts with it (nothing counted); a unit that breaks its
    // syntax is a finding and the walk goes on at its end.
    private void UsacNestedUnit(ref AacBits bits, Node? nodes, int start, int end, UsacState preRollState)
    {
        CodingTally? tally = _tally;
        CodingRecorder? recorder = _recorder;
        UsacState? state = _usacState;
        bool independent = _usacIndependent;
        int pairMask = _usacPairMask;
        bool hasSbr = _hasSbr;
        bool hasPs = _hasPs;
        bool hasEvidence = _hasSbrEvidence;
        int elementCount = _elementCount;
        int elementIds = _elementIds;
        int saved = bits.Narrow(end);
        int audioElements = _audioElementsRead;
        _audioElementsRead = 0;
        _isFillCut = false;
        int slots = _store?.Slots ?? 0;
        int cuts = _cuts.Count;
        _tally = null;
        _recorder = null;
        _usacState = preRollState;
        try
        {
            // A unit that broke its syntax when it was read first is stored whole, behind a marker (below): its bits are read again as they stand, so its elements before the break show as they do
            // in the first reading, and the walk never looks for the cuts of an element that was not read to its end.
            if (bits.IsSkeleton && bits.NextCutIs(CutKind.Lpd, 0))
            {
                bits.TakeCut();
                AacBits raw = bits.RawFrom(start, end);
                UsacUnitBody(ref raw, nodes, start, true);
            }
            else
            {
                UsacUnitBody(ref bits, nodes, start, true);
            }
        }
        catch (Exception e) when (e is BlockError or BlockOverrun)
        {
            _tally = tally;
            // An encoder may state too short a length (libxaac's does), which cuts a fill element off a unit whose audio is whole: that state is taken. Damaged audio can also read to its end at a
            // wrong place and break in what is then taken for a later element, so only a fill element cut in its own bytes counts; in doubt the unit's state is not taken.
            if (!_isFillCut || _audioElementsRead < _setup.Usac!.Elements.Count(element => element.Kind != "EXT"))
            {
                _store?.Truncate(slots);
                _isPreRollLost = true;
                Array.Fill(preRollState.Windows, -1);
            }

            if (!bits.IsSkeleton)
            {
                // The marker: a cut of no bits and the kind of the ACELP and LPC data, which are never empty. The cuts the unit made before it broke are dropped, its bits stay in the skeleton.
                _cuts.RemoveRange(cuts, _cuts.Count - cuts);
                _cuts.Add(new BlockCut(CutKind.Lpd, start, 0, -1));
            }

            Soft("aac.usac-preroll-unit-invalid", "an audio pre-roll element whose access unit breaks the syntax", start, Math.Min(end, bits.Original), null);
        }
        finally
        {
            _tally = tally;
            _recorder = recorder;
            _usacState = state;
            _usacIndependent = independent;
            _usacPairMask = pairMask;
            _hasSbr = hasSbr;
            _hasPs = hasPs;
            _hasSbrEvidence = hasEvidence;
            _elementCount = elementCount;
            _elementIds = elementIds;
            _audioElementsRead = audioElements;
            bits.Restore(saved);
        }

        bits.MoveTo(end);
    }

    // An escapedValue (ISO/IEC 23003-3 Table 19): bits1 bits, and bits2 more where they are all ones, and bits3 more where those are too.
    private int UsacEscaped(ref AacBits bits, Node? n, string name, string description, int bits1, int bits2, int bits3)
    {
        int at = bits.Original;
        int value = (int)bits.Read(bits1);
        if (value == (1 << bits1) - 1 && bits2 > 0)
        {
            int more = (int)bits.Read(bits2);
            value += more;
            if (more == (1 << bits2) - 1 && bits3 > 0)
            {
                value += (int)bits.Read(bits3);
            }
        }

        Field(n, name, at, bits.Original, NodeValue.Integer(value), description);
        return value;
    }
}
