using System.Globalization;
using Encspect.Core;
using Encspect.Host.Measurement;

namespace Encspect.Host;

// One stream's decoding, served to the parser (IDecodeSession): the exception boundary around the decoder, the work
// budget, the front end's stop and the findings the host adds for them. Without a decoder, or without decoding asked for,
// it decodes nothing and only builds the verification from what the parser declares.
internal sealed class DecodeSession : IDecodeSession
{
    private readonly ParserRouter _router;
    private readonly DecodeRun? _run;
    private readonly string _codecId;
    private readonly DecodeSetup _setup;
    private readonly List<Pending> _findings = [];
    private readonly int _bytesPerSample;

    // The decoder's IDecoder.WorkPerInputByte, set when it opens.
    private long _unitsPerByte;
    private IFrameDecoder? _decoder;
    private DecodeStatus _status;

    // What a decoder with a correction file says it applied (ICorrectionDecoder); null for one without or where it did not finish.
    private bool? _appliedCorrection;
    private DecodeRun.GuardedSink? _sink;
    private bool _isFrameWalked;
    private bool _isEnded;
    private bool _isFailed;
    private bool _sawGap;
    private bool _isClosed;
    private int[] _narrow = [];
    private long[] _wide = [];
    private int _lentChannels;
    private int _lentStride;
    private bool _isLentWide;
    private long _framesDecoded;
    private long _framesNotDecoded;

    // Of the frames not decoded, those the parser handed as unreadable: their data were lost.
    private long _framesUnreadable;
    private bool _isAfterUnreadable;
    private bool _isEndAtLoss;
    private long _decodedSamples;
    // Decoded but not written (DecodeContext.Withhold): they count for a whole-stream checksum being over every sample.
    private long _withheldSamples;
    private bool _hasCodedRange;
    private long _codedStart;
    private long _codedEnd;
    private long _work;
    private StreamVerification? _verification;
    private StreamMeasurements? _record;

    // The record's share of the measurements' memory bound, and whether another session has taken the record's place.
    private long _recordBytes;
    private bool _isReplaced;
    private string? _notPossible;
    private bool _hasTrim;
    private long _trimFirst;
    private long _trimEnd;
    private List<(long First, long Samples, WithholdReason Reason)>? _earlyWithheld;
    private List<(long First, long Samples)>? _earlyInnerTrims;
    private List<(long First, long Samples, WithholdReason Reason)>? _earlyDamaged;
    private readonly long[] _earlyOverflow = new long[WithholdReasons.Count];
    private long _earlyEnd;

    private sealed class Pending(Severity severity, string code, string message, Node? node, int count)
    {
        public Severity Severity { get; } = severity;

        public string Code { get; } = code;

        public string Message { get; } = message;

        public Node? Node { get; } = node;

        public int Count { get; set; } = count;
    }

    public DecodeSession(ParserRouter router, AnalysisContext owner, DecodeRun? run, string codecId, DecodeSetup setup, DecodeStatus status)
    {
        _router = router;
        Owner = owner;
        _run = run;
        _codecId = codecId;
        _setup = setup;
        _status = status;
        Replaces = setup.ReplacesMeasurementsOf as DecodeSession;
        _bytesPerSample = setup.BitsPerSample is >= 1 and <= 64 ? CanonicalPcm.BytesPerSample(setup.BitsPerSample) : 0;
    }

    public AnalysisContext Owner { get; }

    // The session whose measurements this one's take the place of (DecodeSetup.ReplacesMeasurementsOf), or null.
    private DecodeSession? Replaces { get; }

    // Drops the figures of a finished, measured session, once; until the replacing session has ended with others, the stream has none.
    public bool TryDropMeasurements()
    {
        if (_isReplaced || _record is null || _verification is null)
        {
            return false;
        }

        _isReplaced = true;
        _run!.ReleaseMeasureMemory(_recordBytes);
        Replace(new StreamMeasurements { Status = MeasurementStatus.NotPossible, Reason = "the decode that was to replace the measurements did not finish" });
        return true;
    }

    public void LeaveOutMeasurements(string reason, WithholdReason withheldAs)
    {
        ArgumentException.ThrowIfNullOrEmpty(reason);
        // Taken before the record is dropped: the one that takes its place has no rate.
        int rate = _record?.SampleRate > 0 ? _record.SampleRate : _setup.Format?.SampleRate ?? 0;
        if (!TryDropMeasurements())
        {
            return;
        }

        long withheld = _decodedSamples + _withheldSamples;
        long lost = Math.Max(0, (_setup.Samples ?? 0) - withheld);
        string amount = MeasurementText.AllWithheldAmount(withheld, withheld + lost, rate);
        var byReason = new long[WithholdReasons.Count];
        byReason[(int)withheldAs] = withheld;
        Replace(new StreamMeasurements
        {
            Status = MeasurementStatus.NotPossible,
            Reason = withheld == 0 ? reason : $"{reason}; all {Counts.Number(withheld)} decoded samples{amount} are withheld ({WithholdReasons.Text(withheldAs)})",
            WithheldSamples = withheld,
            WithheldByReason = WithheldCounts.From(byReason),
            LostSamples = lost,
            Channels = _setup.Channels,
        });
    }

    private void Replace(StreamMeasurements record)
    {
        _run!.ReplaceRecord(_setup.Stream, _verification!, _record!, record);
        _record = record;
    }

    public bool IsDecoding => _decoder is not null && !_isEnded;

    // Opens the decoder; a stream that cannot be decoded is reported (decode.not-possible) and the session decodes nothing.
    public void Open(IDecoder decoder)
    {
        if (_setup.Refusal is { } refusal)
        {
            NotPossible(refusal);
            return;
        }

        try
        {
            _unitsPerByte = decoder.WorkPerInputByte;
            _decoder = decoder.Open(new DecodeContext(_setup, _run!.Token, AddFromDecoder, DeclareOutput, AddWorkFromDecoder, LentToDecoder, WithholdFromDecoder, WithholdWrittenFromDecoder, BreakFromDecoder, _run!.AddTrialWork));
            _status = DecodeStatus.Decoded;
        }
        catch (InvalidDataException ex)
        {
            NotPossible(ex.Message);
        }
        catch (EndOfStreamException)
        {
            NotPossible("The configuration ends in the middle of a structure");
        }
        catch (OperationCanceledException) when (IsCanceledByTheDecoding())
        {
            // A decoder opened after a stop, a sink failure or a crossed budget got a canceled token: nothing is decoded, and the
            // finding is the host's own.
            _isEnded = true;
            EndIfAsked();
        }
        catch (OperationCanceledException ex) when (!Owner.CancellationToken.IsCancellationRequested)
        {
            Fail($"The {_codecId} decoder failed opening the stream", ex);
        }
        catch (Exception ex) when (Analyzer.IsParserBug(ex))
        {
            Fail($"The {_codecId} decoder failed opening the stream", ex);
        }
    }

    // The most samples over all channels the session lends: 64 MiB of 32-bit samples.
    internal const long MaxLentSamples = 1 << 24;

    public SampleBuffers Lend(int samples, int channels, bool needsWide = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(samples);
        ArgumentOutOfRangeException.ThrowIfLessThan(channels, 1);

        _lentChannels = 0;
        _lentStride = 0;
        if (!IsDecoding || (long)samples * channels > MaxLentSamples)
        {
            return default;
        }

        int total = samples * channels;
        if (_narrow.Length < total)
        {
            _narrow = new int[total];
        }

        if (needsWide && _wide.Length < total)
        {
            _wide = new long[total];
        }

        (_lentChannels, _lentStride, _isLentWide) = (channels, samples, needsWide);
        return LentBuffers();
    }

    // The decoder sees the buffers only for a frame the parser walked into them.
    private SampleBuffers LentToDecoder() => _isFrameWalked ? LentBuffers() : default;

    private SampleBuffers LentBuffers() => _lentChannels == 0
        ? default
        : new SampleBuffers(_narrow.AsSpan(0, _lentChannels * _lentStride), _isLentWide ? _wide.AsSpan(0, _lentChannels * _lentStride) : default, _lentChannels, _lentStride);

    public bool Decode(in CodedFrame incoming)
    {
        CodedFrame frame = incoming;
        if (frame.Bytes is null)
        {
            throw new ArgumentException("A coded frame needs its bytes.", nameof(frame));
        }

        if (!IsDecoding)
        {
            return false;
        }

        DecodeRun run = _run!;
        Owner.CancellationToken.ThrowIfCancellationRequested();
        if (EndIfAsked())
        {
            return false;
        }

        // The unit's bytes earn the session's coding the allowance of its decoder, before the unit is decoded.
        if (!frame.HasNoFileBytes)
        {
            run.Allow((long)frame.Bytes.Length + frame.ReleasedBytes + (frame.Correction?.Length ?? 0), _unitsPerByte);
        }

        // The span of the units handed over, lost ones included, which the measurer needs to count a lost first or last unit.
        if (frame.Samples > 0 && frame.FirstSample >= 0)
        {
            long end = frame.FirstSample > long.MaxValue - frame.Samples ? long.MaxValue : frame.FirstSample + frame.Samples;
            (_codedStart, _codedEnd, _hasCodedRange) = _hasCodedRange ? (Math.Min(_codedStart, frame.FirstSample), Math.Max(_codedEnd, end), true) : (frame.FirstSample, end, true);
        }

        if (_isAfterUnreadable)
        {
            frame = frame with { FollowsGap = true };
            _isAfterUnreadable = false;
        }

        _sawGap |= frame.FollowsGap;
        if (frame.IsUnreadable)
        {
            _framesNotDecoded++;
            _framesUnreadable++;
            _isAfterUnreadable = true;
            return IsDecoding;
        }

        if (frame.Doubt is { } doubt && frame.Samples > 0 && frame.FirstSample >= 0)
        {
            WithholdWrittenFromDecoder(frame.FirstSample, frame.Samples, doubt);
        }

        try
        {
            _isFrameWalked = frame.IsWalked;
            int samples = _decoder!.Decode(in frame);
            if (samples < 0)
            {
                throw new InvalidOperationException($"Decode returned {Counts.Number(samples)} samples.");
            }

            _decodedSamples += samples;
            _framesDecoded++;
            CheckFloorOfCharge();
        }
        catch (OperationCanceledException) when (IsCanceledByTheDecoding())
        {
            // The sink's failure, the stop or the budget canceled the decoding's token inside the frame, which then counts as not
            // decoded; the finding is picked from the host's own state below.
            _framesNotDecoded++;
        }
        catch (OperationCanceledException ex) when (!Owner.CancellationToken.IsCancellationRequested)
        {
            // Nothing the host knows explains it (the lead's decision of 2026-10-23): a decoder bug, not a canceled analysis.
            _framesNotDecoded++;
            Fail($"The {_codecId} decoder failed decoding the frame at 0x{frame.Bytes.FileStart:X}", ex);
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
        {
            _framesNotDecoded++;
            string why = ex is EndOfStreamException ? "the data ends inside the frame's coded audio" : ex.Message.TrimEnd('.');
            Add(Severity.Warning, "decode.frame-invalid", $"The {_codecId} decoder could not decode the frame at 0x{frame.Bytes.FileStart:X}: {why}.", FrameNode(frame), 1);
        }
        catch (Exception ex) when (Analyzer.IsParserBug(ex))
        {
            Fail($"The {_codecId} decoder failed decoding the frame at 0x{frame.Bytes.FileStart:X}", ex);
        }

        _isFrameWalked = false;
        if (IsDecoding)
        {
            EndIfAsked();
        }

        return IsDecoding;
    }

    // An OperationCanceledException the host's own state explains: the analysis's token is not canceled, and the front end's stop, a failure of its
    // sink or the budget canceled the decoding's token. Any other one from a decoder is decode.failed; the analysis's own passes through.
    private bool IsCanceledByTheDecoding() =>
        !Owner.CancellationToken.IsCancellationRequested && (_run!.HasSinkFailure || _run.IsStopRequested || _run.IsOutOfBudget);

    // The work a decoder charged over the whole stream so far cannot be less than the fixed charge of the samples it has returned
    // (totals, since a WavPack set returns the samples of all its channels on its final block). A decoder that forgets to charge
    // is a bug that no fixture may pass with. It cannot catch a missing charge for a stage (a pass, a tap): DecoderWorkTests does.
    private void CheckFloorOfCharge()
    {
        UInt128 product = (UInt128)(ulong)DecodeWork.ForSample(_bytesPerSample) * (ulong)_setup.Channels * (ulong)_decodedSamples;

        // The count saturates at a long, so the floor does (a crafted file can state absurd channel counts).
        long floor = product > long.MaxValue ? long.MaxValue : (long)product;
        if (_work < floor)
        {
            throw new InvalidOperationException($"The decoder charged {Counts.Number(_work)} work units for {Counts.Number(_decodedSamples)} samples of {Counts.Of(_setup.Channels, "channel", "channels")}, fewer than the {Counts.Number(floor)} that {Counts.Number(DecodeWork.ForSample(_bytesPerSample))} units for each of them make");
        }
    }

    public void NoteEndAtLoss() => _isEndAtLoss = true;

    public StreamVerification Finish(IReadOnlyList<ChecksumTally> stored)
    {
        ArgumentNullException.ThrowIfNull(stored);

        if (_verification is not null)
        {
            return _verification;
        }

        // A parser that declares an inconsistent tally has a bug, as one that declares two of a name: parse.failed.
        if (stored.Select(t => t.Name).Distinct().Count() != stored.Count)
        {
            throw new ArgumentException("Two checksums have the same name.", nameof(stored));
        }

        foreach (ChecksumTally tally in stored)
        {
            if (tally.Stored < 0 || tally.Checked < 0 || tally.Failed < 0 || tally.Checked > tally.Stored || tally.Failed > tally.Checked)
            {
                throw new ArgumentException($"The checksum \"{tally.Name}\" declares {Counts.Number(tally.Checked)} of {Counts.Number(tally.Stored)} compared and {Counts.Number(tally.Failed)} failed, which cannot be.", nameof(stored));
            }

            if (tally.Covers == ChecksumCoverage.Header && tally.CoversAllAudio)
            {
                throw new ArgumentException($"The header checksum \"{tally.Name}\" cannot cover all of the audio.", nameof(stored));
            }
        }

        IReadOnlyList<ChecksumResult> results = Close(isFinishing: true, stored);
        var tallies = new List<ChecksumTally>(stored.Count);
        foreach (ChecksumTally tally in stored)
        {
            // The host fills in what the decoder compared of the checksums over decoded audio.
            ChecksumResult? result = tally.Covers == ChecksumCoverage.DecodedAudio ? results.FirstOrDefault(r => r.Name == tally.Name) : null;
            tallies.Add(tally.Covers == ChecksumCoverage.DecodedAudio ? tally with { Checked = result?.Checked ?? 0, Failed = result?.Failed ?? 0 } : tally);
        }

        _verification = new StreamVerification
        {
            Decoding = _status,
            DecodedSamples = _decodedSamples,
            // The decoder knows which blocks it applied the correction file to: a stream whose file was applied to none is the lossy part, one it was applied to is not.
            IsLossy = _appliedCorrection is { } applied ? !applied && (_setup.IsLossy || _setup.HasCorrection) : _setup.IsLossy,
            IsCorrected = _appliedCorrection ?? _setup.HasCorrection,
            Checksums = tallies,
        };
        if (_record is not null)
        {
            _run?.LinkRecord(_verification, _record);
        }

        return _verification;
    }

    // The route or the format parser returned without Finish: the decoder still reports what it counted once per stream,
    // and its results are dropped.
    public void EndUnfinished()
    {
        if (!_isClosed)
        {
            Close(isFinishing: false, []);
        }
    }

    // Ends the decoding, once: asks the decoder for its results, flushes the findings to the owner and ends the sink.
    private IReadOnlyList<ChecksumResult> Close(bool isFinishing, IReadOnlyList<ChecksumTally> stored)
    {
        IReadOnlyList<ChecksumResult> results = [];
        if (_isClosed)
        {
            return results;
        }

        _isClosed = true;
        IFrameDecoder? decoder = _decoder;
        _decoder = null;
        if (decoder is not null && !_isFailed)
        {
            bool isComplete = isFinishing && !_isEnded && !_sawGap && _framesNotDecoded == 0 && (_setup.Samples is not { } expected || expected == _decodedSamples + _withheldSamples);
            try
            {
                results = decoder.Finish(new DecodeEnd(isComplete, _framesNotDecoded, _isEndAtLoss || _isAfterUnreadable));
                if (isFinishing)
                {
                    // A session that only measures declares no checksum: what its decoder compared is not wanted.
                    results = Replaces is null ? Validated(results, stored) : [];
                    if (decoder is ICorrectionDecoder correction)
                    {
                        _appliedCorrection = correction.AppliedCorrection;
                    }
                }
            }
            catch (OperationCanceledException) when (IsCanceledByTheDecoding())
            {
                // The host's own state explains it, and its finding ends the session.
                results = [];
                EndIfAsked();
            }
            catch (Exception ex) when (Analyzer.IsParserBug(ex) || (ex is OperationCanceledException && !Owner.CancellationToken.IsCancellationRequested))
            {
                Fail($"The {_codecId} decoder failed ending the stream", ex);
                results = [];
            }

            if (!isFinishing)
            {
                results = [];
            }
        }

        _sink?.EndByHost(_decodedSamples);
        Measure(isFinishing);

        foreach (Pending finding in _findings.Where(f => Replaces is null || f.Severity == Severity.Error))
        {
            Owner.AddFinding(finding.Severity, finding.Code, finding.Message, finding.Node ?? _setup.Stream, finding.Count);
        }

        _findings.Clear();
        _router.Release(this);
        return results;
    }

    // A result that names a checksum the parser did not declare over decoded audio, names one twice, or compares more
    // values than are stored is a decoder bug.
    private IReadOnlyList<ChecksumResult> Validated(IReadOnlyList<ChecksumResult> results, IReadOnlyList<ChecksumTally> stored)
    {
        if (results is null)
        {
            Fail($"The {_codecId} decoder returned no list of results", null);
            return [];
        }

        var seen = new HashSet<string>();
        foreach (ChecksumResult result in results)
        {
            ChecksumTally? tally = result is null ? null : stored.FirstOrDefault(t => t.Name == result.Name && t.Covers == ChecksumCoverage.DecodedAudio);
            if (result is null || tally is null || !seen.Add(result.Name) || result.Checked < 0 || result.Failed < 0 || result.Failed > result.Checked || result.Checked > tally.Stored)
            {
                Fail($"The {_codecId} decoder returned a result for {(result is null ? "nothing" : $"\"{result.Name}\"")} that no declared checksum over decoded audio can hold", null);
                return [];
            }
        }

        return results;
    }

    // The measurements of the stream, attached to its StreamInfo by the host when the analysis ends (docs/design/spectral-analysis.md,
    // "Attaching the result"): the measurer's figures, or why there are none.
    private void Measure(bool isFinishing)
    {
        if (_run is not { IsMeasuring: true } run)
        {
            return;
        }

        StreamMeasurements record;
        if (_sink?.Measurer is { } measurer)
        {
            if (_hasCodedRange)
            {
                measurer.SetCodedRange(_codedStart, _codedEnd);
            }

            record = MeasurementFindings.Finish(measurer, run, _isEnded || _isFailed || _status != DecodeStatus.Decoded, _framesNotDecoded > 0, Add);

            if (record.Status == MeasurementStatus.Incomplete)
            {
                string delivered = _sink.Received == _decodedSamples ? "" : $", and the decoder delivered {Counts.Number(_sink.Received)} samples against the {Counts.Number(_decodedSamples)} it counted as decoded";
                record = record with { Reason = $"{Counts.Of(_framesNotDecoded, "frame was", "frames were")} not decoded{delivered}" };
            }

            // The record stays in the report, so its share of the memory bound stays reserved until the analysis ends.
            long kept;
            try
            {
                run.Options.Measure?.Probe?.Invoke("bytes");
                kept = StreamMeasurer.RecordBytes(record);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                record = MeasurementFindings.Failed(ex, _sink.Format, Add);
                kept = StreamMeasurer.RecordBytes(record);
            }

            _recordBytes = Math.Min(_sink.Reserved, kept);
            run.ReleaseMeasureMemory(_sink.Reserved - _recordBytes);
            _sink.DropMeasurer();
        }
        else if (_sink?.OpenFailure is { } failure)
        {
            record = MeasurementFindings.Failed(failure, _sink.Format, Add);
        }
        else if (_sink?.Refusal is { } refusal)
        {
            if (_sink.IsMemoryLimited)
            {
                Add(Severity.Info, "measure.streams-limited", "More streams than the memory bound of the measurements allows were decoded, or their figures fill it; this one is not measured.", null, 1);
            }

            record = new StreamMeasurements { Status = MeasurementStatus.NotPossible, Reason = $"not measured: {refusal}" };
        }
        else if (_status == DecodeStatus.NotPossible)
        {
            record = new StreamMeasurements { Status = MeasurementStatus.NotPossible, Reason = _notPossible?.TrimEnd('.') };
        }
        else if (!_isFailed && _status == DecodeStatus.Decoded && _decodedSamples > 0)
        {
            record = new StreamMeasurements { Status = MeasurementStatus.NotPossible, Reason = "the decoder wrote no audio to measure" };
        }
        else if (_status == DecodeStatus.Decoded && _setup.Samples is 0 && _framesDecoded == 0 && _framesNotDecoded == 0 && !_isEnded && !_isFailed && !run.IsStopRequested && !run.IsOutOfBudget && !run.HasSinkFailure)
        {
            // The parser states 0 samples and handed no frame (a data chunk with no whole sample frame); a stream whose frames all failed stays Stopped.
            record = new StreamMeasurements { Status = MeasurementStatus.NotPossible, Reason = "the stream holds no samples" };
        }
        else if (_status == DecodeStatus.Decoded && !_isEnded && !_isFailed && _framesDecoded > 0 && _decodedSamples == 0 && !run.IsStopRequested && !run.IsOutOfBudget && !run.HasSinkFailure
            && (_earlyWithheld is { Count: > 0 } || _earlyOverflow.Any(static x => x > 0)))
        {
            // The decoder withheld the output of every unit it decoded, so it never declared an output and no measurer saw the spans: the record keeps their counts.
            var byReason = new long[WithholdReasons.Count];
            foreach ((long _, long samples, WithholdReason reason) in _earlyWithheld ?? [])
            {
                byReason[(int)reason] += samples;
            }

            for (int i = 0; i < byReason.Length; i++)
            {
                byReason[i] += _earlyOverflow[i];
            }

            WithheldCounts counts = WithheldCounts.From(byReason);
            record = new StreamMeasurements
            {
                Status = MeasurementStatus.NotPossible,
                Reason = MeasurementText.AllWithheldReason(counts.Total, counts.Total + Math.Max(0, Math.Max(_setup.Samples ?? 0, _hasCodedRange ? _codedEnd : 0) - counts.Total), _setup.Format?.SampleRate ?? 0),
                WithheldSamples = counts.Total,
                WithheldByReason = counts,
                LostSamples = Math.Max(0, Math.Max(_setup.Samples ?? 0, _hasCodedRange ? _codedEnd : 0) - counts.Total),
                Channels = _setup.Channels,
            };
            Add(Severity.Info, MeasurementText.AllWithheldFinding, MeasurementText.AllWithheldMessage(counts.Total, counts.Total + record.LostSamples, _setup.Format?.SampleRate ?? 0), null, 1);
        }
        else if (_setup.SaysWhenEveryFrameIsLost && _status == DecodeStatus.Decoded && !_isEnded && !_isFailed && _framesDecoded == 0 && _framesUnreadable > 0 && _framesUnreadable == _framesNotDecoded
            && !run.IsStopRequested && !run.IsOutOfBudget && !run.HasSinkFailure)
        {
            record = new StreamMeasurements
            {
                Status = MeasurementStatus.NotPossible,
                Reason = "every frame's data were lost",
                LostSamples = Math.Max(_setup.Samples ?? 0, _hasCodedRange ? _codedEnd : 0),
                Channels = _setup.Channels,
            };
        }
        else
        {
            record = new StreamMeasurements { Status = MeasurementStatus.Stopped };
        }

        if (Replaces is null)
        {
            _record = record;
            run.AddRecord(_setup.Stream, record);
        }
        else
        {
            Replaces.Replace(isFinishing && record.Status is MeasurementStatus.Complete or MeasurementStatus.Incomplete ? record with { IsOfLossyAudio = _setup.IsLossy } : NotReplaced(record));
        }
    }

    // A replacing decode that was stopped, failed or left unfinished gives the stream no figures.
    private StreamMeasurements NotReplaced(StreamMeasurements record)
    {
        string why = record.Reason
            ?? _findings.Find(f => f.Code is "decode.stopped" or "decode.limit" or "decode.failed" or "measure.limit" or "measure.failed")?.Message
            ?? "the decode that was to replace the measurements did not finish";
        return new StreamMeasurements { Status = MeasurementStatus.NotPossible, Reason = why.TrimEnd('.') };
    }

    private bool EndIfAsked()
    {
        DecodeRun run = _run!;
        if (run.HasSinkFailure)
        {
            _isEnded = true;
        }
        else if (run.IsStopRequested)
        {
            _isEnded = true;
            Add(Severity.Info, "decode.stopped", $"Decoding was stopped after {FramesDecoded()}.", null, 1);
        }
        else if (run.IsOutOfBudget)
        {
            _isEnded = true;
            Add(Severity.Info, "decode.limit", $"Decoding stopped after {FramesDecoded()}: its work passed the budget of {Counts.Number(run.Budget)} work units{(run.Options.MaxWork is null ? " that the stream's coded bytes allow" : string.Empty)}.", null, 1);
        }

        if (_isEnded && _status == DecodeStatus.Decoded)
        {
            _status = DecodeStatus.Stopped;
        }

        return _isEnded;
    }

    private string FramesDecoded() => Counts.Of(_framesDecoded, "frame", "frames");

    // Called by the router for a stream whose channels or sample width cannot be decoded.
    public void RefuseSetup()
    {
        NotPossible($"it declares {Counts.Of(_setup.Channels, "channel", "channels")} of {Counts.Of(_setup.BitsPerSample, "bit", "bits")}");
    }

    private void NotPossible(string message)
    {
        _status = DecodeStatus.NotPossible;
        _notPossible = message.TrimEnd('.');
        Add(Severity.Info, "decode.not-possible", $"The stream was not decoded: {_notPossible}.", null, 1);
    }

    private void Fail(string what, Exception? ex)
    {
        _isFailed = true;
        _isEnded = true;
        _status = DecodeStatus.Failed;
        Add(Severity.Error, "decode.failed", ex is null ? $"{what}." : $"{what}: {ex.GetType().Name}: {ex.Message}", null, 1);
    }

    // Findings of one code are reported once with a count, pointing to the first.
    private void Add(Severity severity, string code, string message, Node? node, int count)
    {
        Pending? existing = _findings.Find(f => f.Code == code);
        if (existing is null)
        {
            _findings.Add(new Pending(severity, code, message, node, count));
        }
        else
        {
            existing.Count += count;
        }
    }

    private void AddWorkFromDecoder(long units)
    {
        _work = units > long.MaxValue - _work ? long.MaxValue : _work + units;
        _run!.AddWork(units);
    }

    // Spans withheld before the decoder declared its output (a first unit withheld whole) wait for the sink, which forwards them to the measurer.
    private void WithholdFromDecoder(long first, long samples, WithholdReason reason)
    {
        _withheldSamples += samples;
        if (_sink is null)
        {
            List<(long First, long Samples, WithholdReason Reason)> early = _earlyWithheld ??= [];
            if (early.Count > 0 && early[^1].Reason == reason && early[^1].First + early[^1].Samples == first)
            {
                early[^1] = early[^1] with { Samples = early[^1].Samples + samples };
            }
            else if (early.Count < StreamMeasurer.MaxPendingSpans)
            {
                early.Add((first, samples, reason));
            }
            else if (samples > 0 && Enum.IsDefined(reason))
            {
                // Past the cap the measurer counts a span at once; so does the session, which forwards the tally with the list.
                long clipped = Math.Max(first, _earlyEnd);
                long end = first > long.MaxValue - samples ? long.MaxValue : first + samples;
                if (clipped < end)
                {
                    _earlyOverflow[(int)reason] += end - clipped;
                    _earlyEnd = end;
                }
            }
        }
        else
        {
            _sink.Measurer?.Withhold(first, samples, reason);
        }
    }

    // DecodeContext.BreakMeasurements; before the output is declared nothing has been measured that a gap could follow.
    private void BreakFromDecoder(long position) => _sink?.Measurer?.Break(position);

    // Positions the decoder writes but the measurements leave out (CodedFrame.FailsChecksum, DecodeContext.WithholdFromMeasurements); the
    // front end's sink still gets the output. Spans before the declaration of the output wait for it, as the withheld ones do.
    private void WithholdWrittenFromDecoder(long first, long samples, WithholdReason reason = WithholdReason.ChecksumFailed)
    {
        _run!.Options.Measure?.LeftOut?.Invoke(first, samples);
        if (_sink is not null)
        {
            _sink.Measurer?.WithholdWritten(first, samples, reason);
        }
        else
        {
            List<(long First, long Samples, WithholdReason Reason)> early = _earlyDamaged ??= [];
            if (early.Count > 0 && early[^1].First + early[^1].Samples == first && early[^1].Reason == reason)
            {
                early[^1] = early[^1] with { Samples = early[^1].Samples + samples };
            }
            else if (early.Count < StreamMeasurer.MaxPendingSpans)
            {
                early.Add((first, samples, reason));
            }
        }
    }

    public void Trim(long firstPosition, long endPosition)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(firstPosition);
        ArgumentOutOfRangeException.ThrowIfLessThan(endPosition, firstPosition);
        if (!IsDecoding)
        {
            return;
        }

        (_hasTrim, _trimFirst, _trimEnd) = (true, firstPosition, endPosition);
        _sink?.Measurer?.Trim(firstPosition, endPosition);
    }

    public void TrimInner(long firstPosition, long samples)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(firstPosition);
        ArgumentOutOfRangeException.ThrowIfNegative(samples);
        if (!IsDecoding || samples == 0)
        {
            return;
        }

        if (_sink is null)
        {
            List<(long First, long Samples)> early = _earlyInnerTrims ??= [];
            if (early.Count < StreamMeasurer.MaxPendingSpans)
            {
                early.Add((firstPosition, samples));
            }
        }
        else
        {
            _sink.Measurer?.TrimInner(firstPosition, samples);
        }
    }

    private void AddFromDecoder(Severity severity, string code, string message, Node? node, int count) => Add(severity, code, message, node, count);

    private IPcmSink DeclareOutput(PcmFormat format)
    {
        if (_sink is not null)
        {
            throw new InvalidOperationException("DeclareOutput is called once per stream.");
        }

        _sink = _run!.OpenSink(new DecodedStream(_codecId, _setup.Stream, format), isMeasureOnly: Replaces is not null);
        if (_sink.Measurer is { } measurer)
        {
            if (_hasTrim)
            {
                measurer.Trim(_trimFirst, _trimEnd);
            }

            foreach ((long first, long samples) in _earlyInnerTrims ?? [])
            {
                measurer.TrimInner(first, samples);
            }

            foreach ((long first, long samples, WithholdReason reason) in _earlyDamaged ?? [])
            {
                measurer.WithholdWritten(first, samples, reason);
            }

            foreach ((long first, long samples, WithholdReason reason) in _earlyWithheld ?? [])
            {
                measurer.Withhold(first, samples, reason);
            }

            for (int i = 0; i < _earlyOverflow.Length; i++)
            {
                measurer.WithholdPastTheCap(_earlyOverflow[i], (WithholdReason)i);
            }
        }

        _earlyWithheld = null;
        _earlyInnerTrims = null;
        _earlyDamaged = null;
        return _sink;
    }

    private static Node FrameNode(in CodedFrame frame)
    {
        if (frame.Node is { } own)
        {
            return own;
        }

        MappedBytes bytes = frame.Bytes;
        IReadOnlyList<ByteRange> ranges = bytes.FileRanges();
        return new Node(frame.NodeName, bytes.FileStart, bytes.FileEnd - bytes.FileStart) { Ranges = ranges.Count > 1 ? ranges : null };
    }
}
