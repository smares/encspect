using Encspect.Core;

namespace Encspect.Formats.Ac3;

// The two EMDF payloads that state levels (ETSI TS 102 366 H.3): 1, program loudness data (H.3.1), whose loudness, peak and range values the analysis keeps,
// and 4, dynamic range compression data for portable devices (H.3.4). The values of the moment and the portable gain also become series. Both are bit-packed; "byte boundary" is counted from the payload's start.
internal sealed partial class FrameSyntax
{
    // hrloudrelgat, hrloudspchgat, hrloudstrm3s and hrtruepk in tenths, by code (Tables H.3.3 and H.3.4).
    private static readonly int[] HighResolutionTenths = [-4, -3, -2, -1, 1, 2, 3, 4];

    private int LF(string name, int width, string description, Func<int, NodeValue>? value = null)
    {
        Need(width);
        return F(name, width, description, value, Topics.LoudnessMetadata);
    }

    private bool LFlag(string name, string description) => LF(name, 1, description, BooleanValue) != 0;

    private static NodeValue Tenths(int tenths, string unit) => NodeValue.Decimal(tenths / 10.0, 1, unit);

    // A field whose value is a level in tenths: base + step * code.
    private int Level(string name, int width, int offset, int step, string unit, string description) =>
        offset + (step * LF(name, width, description, v => Tenths(offset + (step * v), unit)));

    private int HighResolution(string name, string unit, string description) =>
        HighResolutionTenths[LF(name, 3, description, v => NodeValue.Decimal(HighResolutionTenths[v] / 10.0, 1, unit, showsSign: true))];

    // The extended and maximum fields: (code - 1 024) / 10 (H.3.1.3.32 to H.3.1.3.50).
    private int Extended(string name, string unit, string description) => Level(name, 11, -1024, 1, unit, description);

    // version and, where it is 3, extended_version added to it. field: the last of the two read, whose node a finding about the version points to.
    private int PayloadVersion(string description, out string field)
    {
        field = "Version";
        int version = LF(field, 2, description);
        if (version != 3)
        {
            return version;
        }

        field = "Version Extension";
        return version + LF(field, 4, description);
    }

    private void SkipToPayloadByte(int start, string description)
    {
        int fill = (8 - ((_b.Position - start) & 7)) & 7;
        if (fill > 0 && LF("Fill Bits", fill, description) != 0)
        {
            Report(Issue.EmdfReserved, "Fill Bits", _lastStart, _lastEnd, "the bits that fill a loudness or portable device DRC payload to a byte boundary are not 0 (H.3.1.2, H.3.4.2)");
        }
    }

    private void UnreadPayloadRest(int end, string description)
    {
        if (end > _b.Position)
        {
            _t?.Field("Payload Data", _b.Position, end, NodeValue.Integer(end - _b.Position, "bits"), description, Topics.LoudnessMetadata);
            _b.MoveTo(end);
        }
    }

    private void Loudness(int group, int start, int end)
    {
        _emdfBound = end;
        try
        {
            int version = PayloadVersion(Explain.LoudnessVersion, out string versionField);
            if (version != 1)
            {
                Report(Issue.LoudnessVersion, versionField, _lastStart, _lastEnd, $"the loudness payload has version {version}, and H.3.1.3.1 defines 1");
                UnreadPayloadRest(end, Explain.LoudnessUnread);
                return;
            }

            if (LFlag("HasDialogueChannels", Explain.Dialchane))
            {
                LF("Dialogue Channels", 3, Explain.Dialchan, v => Ac3Names.DialogueChannels(v));
            }

            int practice = LF("Loudness Practice", 4, Explain.Loudpractyp, v => Ac3Names.LoudnessPractice(v));
            bool? isDialogueCorrected = null;
            int? correctionGating = null, measurementGating = null;
            if (practice != 0)
            {
                isDialogueCorrected = LFlag("IsDialogueGatedCorrection", Explain.Loudcorrdialgat);
                LF("Loudness Correction Type", 1, Explain.Loudcorrtyp, v => v == 0 ? "0 (infinite look-ahead)" : "1 (real time)");
            }

            int? relative = null, speech = null, shortTerm = null, truePeak = null, maxShortTerm = null, maxTruePeak = null, range = null, momentary = null, maxMomentary = null;
            (string Name, int Start, int End) relativeField = default, speechField = default;
            bool isRelativeExtended = false, isSpeechExtended = false;
            if (LFlag("HasRelativeGatedLoudness", Explain.Loudrelgate))
            {
                relative = Level("Relative Gated Loudness", 7, -580, 5, "LUFS", Explain.Loudrelgat);
                relativeField = ("Relative Gated Loudness", _lastStart, _lastEnd);
            }

            if (LFlag("HasSpeechGatedLoudness", Explain.Loudspchgate))
            {
                speech = Level("Speech-Gated Loudness", 7, -580, 5, "LUFS", Explain.Loudspchgat);
                speechField = ("Speech-Gated Loudness", _lastStart, _lastEnd);
            }

            if (LFlag("HasShortTermLoudness", Explain.Loudstrm3se))
            {
                shortTerm = Level("Short-Term Loudness", 8, -1160, 5, "LUFS", Explain.Loudstrm3s);
            }

            if (LFlag("HasTruePeak", Explain.Truepke))
            {
                truePeak = Level("True Peak", 8, -1160, 5, "dBTP", Explain.Truepk);
            }

            if (LFlag("HasDownmixLoudnessOffset", Explain.Dmixloudoffste))
            {
                LF("Downmix Loudness Offset", 5, Explain.Dmixloudoffst, v => v == 31 ? "31 (reserved, read as 0 LU)" : NodeValue.Decimal((v - 15) / 2.0, 1, "LU", showsSign: true));
            }

            if (LFlag("HasProgramBoundary", Explain.Prgmbndye))
            {
                ProgramBoundary();
            }

            SkipToPayloadByte(start, Explain.LoudnessFill);
            if (relative is not null && LFlag("HasHighResolutionRelativeGatedLoudness", Explain.Hrloudrelgate))
            {
                relative += HighResolution("High Resolution Relative Gated Loudness", "LU", Explain.Hrloudrelgat);
            }

            if (speech is not null && LFlag("HasHighResolutionSpeechGatedLoudness", Explain.Hrloudspchgate))
            {
                speech += HighResolution("High Resolution Speech-Gated Loudness", "LU", Explain.Hrloudspchgat);
            }

            if (shortTerm is not null && LFlag("HasHighResolutionShortTermLoudness", Explain.Hrloudstrm3se))
            {
                shortTerm += HighResolution("High Resolution Short-Term Loudness", "LU", Explain.Hrloudstrm3s);
            }

            if (truePeak is not null && LFlag("HasHighResolutionTruePeak", Explain.Hrtruepke))
            {
                truePeak += HighResolution("High Resolution True Peak", "dB", Explain.Hrtruepk);
            }

            if (isDialogueCorrected == true)
            {
                correctionGating = LF("Correction Dialogue Gating", 3, Explain.Loudcorrdialgattyp, v => Ac3Names.DialogueGating(v));
            }

            if (relative is null && LFlag("HasExtendedRelativeGatedLoudness", Explain.Extloudrelgate))
            {
                relative = Extended("Extended Relative Gated Loudness", "LUFS", Explain.Extloudrelgat);
                relativeField = ("Extended Relative Gated Loudness", _lastStart, _lastEnd);
                isRelativeExtended = true;
            }

            if (speech is null && LFlag("HasExtendedSpeechGatedLoudness", Explain.Extloudspchgate))
            {
                speech = Extended("Extended Speech-Gated Loudness", "LUFS", Explain.Extloudspchgat);
                speechField = ("Extended Speech-Gated Loudness", _lastStart, _lastEnd);
                isSpeechExtended = true;
            }

            if (speech is not null)
            {
                measurementGating = LF("Measurement Dialogue Gating", 3, Explain.Loudspchdialgattyp, v => Ac3Names.DialogueGating(v));
            }

            if (shortTerm is null && LFlag("HasExtendedShortTermLoudness", Explain.Extloudstrm3se))
            {
                shortTerm = Extended("Extended Short-Term Loudness", "LUFS", Explain.Extloudstrm3s);
            }

            if (truePeak is null && LFlag("HasExtendedTruePeak", Explain.Exttruepke))
            {
                truePeak = Extended("Extended True Peak", "dBTP", Explain.Exttruepk);
            }

            if (LFlag("HasMaximumShortTermLoudness", Explain.Maxloudstrm3se))
            {
                maxShortTerm = Extended("Maximum Short-Term Loudness", "LUFS", Explain.Maxloudstrm3s);
            }

            if (LFlag("HasMaximumTruePeak", Explain.Maxtruepke))
            {
                maxTruePeak = Extended("Maximum True Peak", "dBTP", Explain.Maxtruepk);
            }

            if (LFlag("HasLoudnessRange", Explain.Lrae))
            {
                range = Level("Loudness Range", 10, 0, 1, "LU", Explain.Lra);
                LF("Loudness Range Practice", 3, Explain.Lrapractyp, v => Ac3Names.LoudnessRangePractice(v));
            }

            if (LFlag("HasMomentaryLoudness", Explain.Loudmntrye))
            {
                momentary = Extended("Momentary Loudness", "LUFS", Explain.Loudmntry);
            }

            if (LFlag("HasMaximumMomentaryLoudness", Explain.Maxloudmntrye))
            {
                maxMomentary = Extended("Maximum Momentary Loudness", "LUFS", Explain.Maxloudmntry);
            }

            SkipToPayloadByte(start, Explain.LoudnessFill);
            UnreadPayloadRest(end, Explain.LoudnessExtra);
            _r.Loudness.Add(new EmdfLoudness(relative, isRelativeExtended, speech, isSpeechExtended, maxShortTerm, maxMomentary, maxTruePeak, range, shortTerm, momentary, truePeak));

            // dialnorm has to match the loudness that the correction was gated by (H.3.1.3.8, .10, .32, .34), to the dB it states; a speech-gated value measured with another gating type than
            // the correction's "shall not be used to set the value of the dialnorm field" (H.3.1.3.35), and dialnorm says only -31 to -1 dB (4.4.2.8). Its reserved 0 has a finding of its own,
            // and the two programs of a 1+1 stream have one dialnorm each, of which the payload names none.
            int? matched = isDialogueCorrected switch { false => relative, true when correctionGating == measurementGating => speech, _ => null };
            if (matched is { } loudness && _acmod != 0 && _r.Dialnorm > 0 && Math.Abs(Math.Clamp(loudness, -310, -10) + (10 * _r.Dialnorm)) > 5)
            {
                (string name, int from, int to) = isDialogueCorrected == true ? speechField : relativeField;
                Report(Issue.LoudnessDialnorm, name, from, to,
                    string.Create(System.Globalization.CultureInfo.InvariantCulture, $"the {(isDialogueCorrected == true ? "speech" : "relative")} gated loudness is {loudness / 10.0:F1} LUFS and dialnorm is -{_r.Dialnorm} dB"));
            }
        }
        catch (EndOfStreamException)
        {
            Report(Issue.LoudnessShort, "Payload", group, end, "the loudness payload ends inside its fields (H.3.1.2)");
            _b.MoveTo(Math.Min(end, _b.Limit));
        }
    }

    // prgmbndy is a power of two sent as zero bits closed by a one: each bit read doubles it, from 1 (H.3.1.3.18).
    private void ProgramBoundary()
    {
        int start = _b.Position;
        int bits = 0;
        do
        {
            Need(1);
            bits++;
        }
        while (_b.Read(1) == 0);

        if (bits > 9)
        {
            Report(Issue.EmdfReserved, "Program Boundary Distance", start, _b.Position, "prgmbndy is above the 512 syncframes that H.3.1.3.18 limits it to");
        }

        _t?.Field("Program Boundary Distance", start, _b.Position,
            bits <= 30 ? NodeValue.Integer(1L << bits, "syncframes", "syncframe") : $"over 2^30 syncframes ({Counts.Number(bits)} bits)", Explain.PrgmbndyBit, Topics.LoudnessMetadata);
        LF("Boundary Direction", 1, Explain.EndOrStart, v => v == 0 ? "0 (the previous boundary)" : "1 (the next boundary)");
        if (LFlag("HasBoundarySampleOffset", Explain.Prgmbndyoffste))
        {
            LF("Boundary Sample Offset", 11, Explain.Prgmbndyoffst, v => NodeValue.Integer(v, "samples", "sample"));
        }
    }

    private void PortableDrc(int group, int start, int end)
    {
        _emdfBound = end;
        try
        {
            int version = PayloadVersion(Explain.PortableDrcVersion, out string versionField);
            if (version != 0)
            {
                Report(Issue.LoudnessVersion, versionField, _lastStart, _lastEnd, $"the portable device DRC payload has version {version}, and H.3.4.3.1 defines 0");
                UnreadPayloadRest(end, Explain.LoudnessUnread);
                return;
            }

            if (LFlag("HasPortableDrc", Explain.Portdrce))
            {
                _r.PortableDrc = Tables.CompressionHundredthsDb[LF("Portable DRC Gain Word", 8, Explain.Portdrc, Ac3Names.Compression)];
            }

            if (LFlag("HasDrcProfile", Explain.Drcprofinfoe))
            {
                LF("Portable DRC Profile", 3, Explain.Portdrcprof, v => Ac3Names.DrcProfile(v));
            }

            SkipToPayloadByte(start, Explain.PortableDrcFill);
            UnreadPayloadRest(end, Explain.LoudnessExtra);
        }
        catch (EndOfStreamException)
        {
            Report(Issue.LoudnessShort, "Payload", group, end, "the portable device DRC payload ends inside its fields (H.3.4.2)");
            _b.MoveTo(Math.Min(end, _b.Limit));
        }
    }
}
