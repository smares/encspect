// Derived from libwavpack 5.6.0 (unpack_utils.c, unpack.c and open_utils.c), Copyright (c) 1998 - 2022 David Bryant, under the BSD 3-clause license.
// The license text is in THIRD-PARTY-NOTICES.md.

using Encspect.Core;
using Syntax = Encspect.Formats.WavPack.Decode;

namespace Encspect.Formats.WavPack.Decoding;

// The decoding of one WavPack stream: the blocks the parser hands over, one by one in file order. The blocks from one with
// the initial flag to one with the final flag carry the channels of the same samples, so a block is decoded where it comes,
// its samples are kept in planes until the set's final block, and that block gives the set's samples to the sink and the
// MD5. The set is the unit the contract counts: Decode returns 0 for the blocks before the final one and the set's
// samples on it. libwavpack 5.6.0 (unpack_utils.c WavpackUnpackSamples, unpack.c, open_utils.c) is the reference; where it
// mutes a block and goes on, this decoder also does, and where it would read a stream it cannot make sense of it refuses the block.
internal sealed class StreamDecoder : IFrameDecoder, ICorrectionDecoder
{
    // The samples of all the channels of one set a decoder holds: 2^24, 64 MiB of 32-bit values. A set past it is
    // decoded block by block, its CRCs compared, and its audio neither output nor hashed.
    internal const long MaxSetSamples = 1 << 24;

    private const int DefaultMaxStreams = Syntax.OldMaxStreams;

    // The work of one decorrelation pass on one sample of one channel (libwavpack's decorr_mono_pass and decorr_stereo_pass).
    internal const long WorkPerPass = 11;

    // Measured, not designed (docs/design/decoders.md, "As built: the work budget"): a PCM sample of a channel costs about 25 ns beyond its
    // passes whatever its width, 2.5 times what DecodeWork.ForSample says, so the entropy decoder's word, the mute check, the CRC and the copy
    // into the set's planes are charged on top of it; restoring the bits of a float costs about 7 ns more.
    internal const long WorkPerPcmSample = 24;

    // What decoding a hybrid block with its correction block costs a sample of a channel beyond the passes (the correction's read, the shaping of the error, the
    // sample-by-sample form of the passes, which cannot run block-wide because each correction feeds the next sample).
    internal const long WorkPerCorrectedSample = 112;
    internal const long WorkPerFloatSample = 16;

    private readonly OutOfRangeSamples _outOfRange = new();
    private readonly DecodeContext _context;
    private readonly int _channels;
    private readonly long _workPerSample;
    private readonly BlockContents _contents = new();
    private readonly PcmBlockDecoder _pcm = new();
    private readonly DsdBlockDecoder _dsd = new();

    // What the stream says about itself, settled by the first blocks as libwavpack settles it when it opens a file.
    private bool _hasAudio;
    private bool _isDsd;
    private int _dsdShift;
    private bool _isFloat;
    private int _bytesPerSample;
    private int _sampleRate;
    private ChannelInfoValue? _channelInfo;
    private int _qmode;
    private int _layoutChannels;
    private byte[]? _reordering;
    private bool _isQmodeFrozen;
    private bool _sawHybrid;

    // The hybrid blocks decoded with their correction block, and those that were not: the blocks of the pair without a correction block the correction file
    // holds that matches them (or one whose checksum fails) are decoded as the lossy part, as libwavpack decodes them.
    private long _correctedBlocks;
    private long _uncorrectedBlocks;

    // The MD5 the file stores (the last block's), and the node of the sub-block that holds it.
    private byte[]? _storedMd5;
    private Node? _md5Node;

    private AudioDigest? _digest;
    private IPcmSink? _sink;

    // The set being gathered.
    private bool _inSet;
    private long _setPosition;
    private long _setBlockIndex;
    private int _setSamples;
    private int _setChannels;
    private int _setBlocks;
    private bool _isSetOversized;
    private bool _isSetFailed;

    // A block of the set fails a check: the block checksum the parser compared, or the CRC or the extra CRC of its decoded audio, a muted
    // block's included. The measurements withhold the whole set (docs/design/damaged-units.md), since they withhold positions, not channels.
    private bool _isSetDamaged;
    private int[] _planes = [];

    private long _crcChecked;
    private long _crcFailed;
    private long _extraChecked;
    private long _extraFailed;
    private bool _isDigestIncomplete;
    private bool _isOversizeSeen;
    private long _oversizeIndex;

    public StreamDecoder(DecodeContext context)
    {
        _context = context;
        _channels = context.Setup.Channels;
        _workPerSample = DecodeWork.ForSample(CanonicalPcm.BytesPerSample(context.Setup.BitsPerSample));
    }

    public int Decode(in CodedFrame frame)
    {
        ReadOnlySpan<byte> data = frame.Bytes.Span;
        if (data.Length < BlockHeader.Length)
        {
            throw new EndOfStreamException();
        }

        if (!BlockHeader.IsPlausible(data))
        {
            throw new InvalidDataException("The block does not start with a header libwavpack takes");
        }

        var header = new BlockHeader(data);
        if (frame.FollowsGap)
        {
            Abandon();
        }

        if (header.Version is < BlockHeader.MinVersion or > BlockHeader.MaxVersion)
        {
            throw new InvalidDataException($"The block has stream version 0x{header.Version:X3}, which libwavpack does not decode");
        }

        _contents.Read(data, header, _channelInfo is not null);
        BlockHeader? correction = null;
        if (header.HasAudio && header.IsHybrid && frame.Correction is { } correctionBytes)
        {
            ReadOnlySpan<byte> correctionData = correctionBytes.Span;
            if (correctionData.Length < BlockHeader.Length || !BlockHeader.IsPlausible(correctionData))
            {
                throw new InvalidDataException("The correction block does not start with a header libwavpack takes");
            }

            correction = new BlockHeader(correctionData);
            _contents.ReadCorrection(correctionData, correction.Value, _channelInfo is not null);
        }

        Settle(frame, header, correction is not null);
        if (!header.HasAudio)
        {
            return 0;
        }

        return Block(frame, data, header, correction);
    }

    public bool AppliedCorrection => _correctedBlocks > 0;

    // The facts the blocks give about the stream: the channel info and sample rate of the first ones, the qualify mode up to
    // the first block with audio, and the last MD5.
    private void Settle(in CodedFrame frame, in BlockHeader header, bool isCorrected)
    {
        if (_channelInfo is null && _contents.ChannelInfo is { } info)
        {
            _channelInfo = info;
        }

        if (_sampleRate == 0 && _contents.SampleRate is > 0 and { } rate)
        {
            _sampleRate = rate;
        }

        if (!_isQmodeFrozen && _contents.HasNewConfig)
        {
            _qmode = _contents.QualifyMode;
            _layoutChannels = _contents.LayoutChannels;
            _reordering = _contents.ReorderingLength > 0 ? _contents.Reordering.AsSpan(0, _contents.ReorderingLength).ToArray() : null;
        }

        if (_contents.Md5 is { } md5)
        {
            ReadOnlySpan<byte> data = frame.Bytes.Span;
            _storedMd5 = data.Slice(md5.Start, 16).ToArray();
            long at = frame.Bytes.IsOpaque ? Nodes.OffsetInOpaque(frame.Bytes, _contents.Md5Position) : frame.Bytes.OffsetOf(_contents.Md5Position);
            _md5Node = new Node(SubBlockIds.Name(md5.IsAlternate ? SubBlockIds.AltMd5Checksum : SubBlockIds.Md5Checksum), at, _contents.Md5HeaderLength + _contents.Md5Size);
        }

        if (header.HasAudio)
        {
            if (header.IsHybrid && !isCorrected)
            {
                _sawHybrid = true;
                _uncorrectedBlocks++;
            }
        }
    }

    private int Block(in CodedFrame frame, ReadOnlySpan<byte> data, in BlockHeader header, BlockHeader? correction)
    {
        if (!_hasAudio)
        {
            _hasAudio = true;
            _isDsd = header.IsDsd;
            _isFloat = header.IsFloat;
            _bytesPerSample = _isDsd ? 1 : header.BytesPerSample;
            if (_isDsd && _contents.Dsd.Length >= 1)
            {
                _dsdShift = Math.Min((int)data[_contents.Dsd.Start], 31);
            }

            if (_sampleRate == 0)
            {
                _sampleRate = header.SampleRate != 0 ? header.SampleRate : 44100;
            }

            _isQmodeFrozen = true;
        }

        if (header.IsInitial)
        {
            Abandon();
            _inSet = true;
            _setPosition = Math.Max(0, frame.FirstSample);
            _setBlockIndex = header.BlockIndex;
            _setSamples = (int)header.Samples;
            _setChannels = 0;
            _setBlocks = 0;
            _isSetOversized = false;
            _isSetFailed = false;
            _isSetDamaged = false;
        }
        else if (!_inSet)
        {
            // libwavpack reads on to the next block that starts a set; the samples it skips are missing from the MD5.
            _isDigestIncomplete = true;
            return 0;
        }

        _setBlocks++;
        bool isMono = (header.Flags & BlockHeader.MonoFlag) != 0;
        int blockChannels = isMono ? 1 : 2;
        if (header.IsDsd != _isDsd)
        {
            _isSetFailed = true;
            throw new InvalidDataException("The block is DSD where the first block of the stream is not, or is not where it is");
        }

        if (_setChannels + blockChannels > _channels)
        {
            _isSetFailed = true;
            throw new InvalidDataException($"The blocks of the set hold more than the {Counts.Of(_channels, "channel", "channels")} of the stream");
        }

        int samples = _setSamples;

        // unpack_samples (unpack.c 89, unpack_dsd.c 74) also tests the block's index against the sample index, but unpack_init
        // (open_utils.c 357) sets that index from every block's own header, so only the sample count mutes a block.
        bool isMuted = header.Samples < samples;
        long needed = (long)(_setChannels + blockChannels) * samples;
        if (needed > MaxSetSamples)
        {
            _isSetOversized = true;
        }

        // A hybrid block with its correction block is decoded to the lossless audio and compared with the CRC of the correction block's header, which libwavpack
        // copies over the main block's (open_utils.c 1043-1044); the main header's is the CRC of the lossy audio.
        bool isCorrected = correction is not null;
        if (isCorrected)
        {
            _correctedBlocks++;
        }

        uint blockCrc = correction?.Crc ?? header.Crc;
        bool isCrcValid;
        bool hasExtra = false;
        bool isExtraValid = true;
        ReadOnlySpan<int> decoded;
        int width = (header.Flags & (BlockHeader.MonoFlag | BlockHeader.FalseStereoFlag)) != 0 ? 1 : 2;
        try
        {
            Charge(data, header, isMuted, blockChannels, width, samples, isCorrected);
            if (isMuted)
            {
                isCrcValid = uint.MaxValue == blockCrc;
                decoded = MutedSamples(samples * width);
            }
            else if (_isDsd)
            {
                (bool isDsdMuted, uint crc) = _dsd.Decode(data, header, _contents, samples, _context.CancellationToken);
                isCrcValid = crc == blockCrc;
                decoded = _dsd.Bytes;
                isMuted = isDsdMuted;
            }
            else
            {
                BlockOutcome outcome = isCorrected
                    ? _pcm.DecodeCorrected(data, frame.Correction!.Span, header, blockCrc, _contents, samples, _context.CancellationToken)
                    : _pcm.Decode(data, header, _contents, samples, _context.CancellationToken);
                isCrcValid = outcome.IsCrcValid;
                hasExtra = outcome.HasExtra;
                isExtraValid = outcome.IsExtraCrcValid;
                decoded = _pcm.Samples;
                isMuted = outcome.IsMuted;
            }
        }
        catch (InvalidDataException)
        {
            _isSetFailed = true;
            throw;
        }

        // A hybrid block of a pair that has no correction block is decoded as the lossy part and its lossy CRC holds, but libwavpack counts it as an error
        // (read_wvc_block), and the stream is not the lossless audio the pair stands for: the block counts as failed and its set is withheld.
        bool isMissing = !isCorrected && header.IsHybrid && _context.Setup.HasCorrection;
        _isSetDamaged |= frame.FailsChecksum || !isCrcValid || (hasExtra && !isExtraValid) || isMissing;
        _crcChecked++;

        if (isMissing && isCrcValid)
        {
            _crcFailed++;
            _context.AddFinding(Severity.Warning, "wavpack.correction-block-missing",
                $"The hybrid block at 0x{frame.Bytes.FileStart:X} was decoded without a correction block: the correction file (.wvc) has none that matches it, or the one that does fails its checksum or is cut. libwavpack counts it as an error.",
                Nodes.BlockCrc(frame.Bytes, header.Crc));
        }

        if (!isCrcValid)
        {
            _crcFailed++;
            _context.AddFinding(Severity.Warning, "wavpack.audio-crc-mismatch",
                $"The decoded audio of the block at 0x{frame.Bytes.FileStart:X} does not have the CRC {(isCorrected ? "its correction block's header" : "its header")} stores{(isMuted ? " (the block's data ends early or holds samples libwavpack takes for corrupt, so it is muted)" : string.Empty)}.",
                Nodes.BlockCrc(frame.Bytes, blockCrc));
        }

        if (hasExtra)
        {
            _extraChecked++;
            if (!isExtraValid)
            {
                _extraFailed++;
                _context.AddFinding(Severity.Warning, "wavpack.audio-crc-mismatch",
                    $"The extra bits of the block at 0x{frame.Bytes.FileStart:X} do not have the CRC their bitstream stores.",
                    _contents.IsExtraInCorrection ? Nodes.BlockCrc(frame.Bytes, header.Crc) : Nodes.ExtraCrc(frame.Bytes, _contents));
            }
        }

        if (!_isSetOversized)
        {
            Keep(decoded, width, blockChannels, samples, header);

            // The integer words of a lossless block, and of a hybrid one with its correction, can leave the bytes per sample (a lossy block is clipped to them in Fixup). The
            // block CRC is over the words before Fixup, and the MD5 over their low bytes, so both stand.
            if (!_isDsd && !_isFloat)
            {
                _outOfRange.Confine(_planes.AsSpan(_setChannels * samples, blockChannels * samples), samples, blockChannels, samples, _bytesPerSample * 8, _setPosition, frame, _setChannels);
            }
        }

        _setChannels += blockChannels;
        int maxStreams = _channelInfo?.Streams ?? DefaultMaxStreams;
        if (!header.IsFinal && _setBlocks < maxStreams && _setChannels < _channels)
        {
            return 0;
        }

        return Complete(frame);
    }

    // The work of one block, charged before it is decoded (docs/design/decoders.md, "Work instead of samples"). Every block is charged
    // as it is decoded, the blocks of a set that never completes included, so the budget bounds them.
    //   - the fixed work of each sample of each channel the block outputs, a muted block's too;
    //   - 16 a byte of the bitstream sub-blocks it reads (the main one, the extra one of floats and of integers above 24 bits, the DSD data);
    //   - 11 a decorrelation pass for each sample of each channel the passes run on;
    //   - DSD: 16 more a byte of each channel in the fast mode and 64 in the high mode, and the setup of the block's tables.
    private void Charge(ReadOnlySpan<byte> data, in BlockHeader header, bool isMuted, int blockChannels, int width, int samples, bool isCorrected)
    {
        long perSample = _workPerSample + (_isDsd ? 0 : WorkPerPcmSample + (header.IsFloat ? WorkPerFloatSample : 0));
        _context.AddWork(checked(perSample * blockChannels * samples));
        if (isMuted)
        {
            return;
        }

        if (_isDsd)
        {
            ReadOnlySpan<byte> dsd = data.Slice(_contents.Dsd.Start, _contents.Dsd.Length);
            _context.AddWork(checked(DecodeWork.PerCodedByte * dsd.Length));
            _context.AddWork(DsdBlockDecoder.SetupWork(dsd));
            _context.AddWork(checked(DsdBlockDecoder.WorkPerByte(dsd) * width * samples));
            return;
        }

        _context.AddWork(checked(DecodeWork.PerCodedByte * (_contents.Bitstream.Length + _contents.ExtraBitstream.Length + _contents.CorrectionBitstream.Length)));
        _context.AddWork(checked(WorkPerPass * _contents.Passes * width * samples));
        if (isCorrected)
        {
            _context.AddWork(checked(WorkPerCorrectedSample * width * samples));
        }
    }

    private int[] _muted = [];

    private ReadOnlySpan<int> MutedSamples(int count)
    {
        if (_muted.Length < count)
        {
            _muted = new int[count];
        }

        _muted.AsSpan(0, count).Fill(_isDsd ? 0x55 : 0);
        return _muted.AsSpan(0, count);
    }

    // The ints the planes' growth copied on this thread, for the test that holds the growth to linear in the set's size.
    [ThreadStatic]
    internal static long PlaneCopies;

    // Puts the block's channels into the set's planes.
    private void Keep(ReadOnlySpan<int> decoded, int width, int blockChannels, int samples, in BlockHeader header)
    {
        int needed = (_setChannels + blockChannels) * samples;
        if (_planes.Length < needed)
        {
            // Grown geometrically, up to what the whole set holds, so the copies of a set of many blocks add up to a few times its size.
            int whole = (int)Math.Min(MaxSetSamples, (long)_channels * samples);
            int[] grown = new int[Math.Max(needed, (int)Math.Min(whole, (long)_planes.Length * 2))];
            _planes.AsSpan(0, _setChannels * samples).CopyTo(grown);
            PlaneCopies += _setChannels * (long)samples;
            _planes = grown;
        }

        Span<int> first = _planes.AsSpan(_setChannels * samples, samples);
        if (width == 1)
        {
            decoded[..samples].CopyTo(first);
            if (blockChannels == 2)
            {
                decoded[..samples].CopyTo(_planes.AsSpan((_setChannels + 1) * samples, samples));
            }

            return;
        }

        Span<int> second = _planes.AsSpan((_setChannels + 1) * samples, samples);
        for (int i = 0; i < samples; i++)
        {
            first[i] = decoded[2 * i];
            second[i] = decoded[(2 * i) + 1];
        }
    }

    // The set's final block: the samples go to the sink and the MD5.
    private int Complete(in CodedFrame frame)
    {
        _inSet = false;
        int samples = _setSamples;
        if (_isSetFailed)
        {
            _isDigestIncomplete = true;
            return 0;
        }

        if (_setChannels != _channels)
        {
            _isDigestIncomplete = true;
            throw new InvalidDataException($"The blocks of the set hold {Counts.Of(_setChannels, "channel", "channels")}, but the stream has {Counts.Number(_channels)}");
        }

        if (_isSetOversized)
        {
            _isDigestIncomplete = true;
            if (!_isOversizeSeen)
            {
                _isOversizeSeen = true;
                _oversizeIndex = _setBlockIndex;
            }

            return samples;
        }

        ReadOnlySpan<int> planes = _planes.AsSpan(0, _channels * samples);
        if (_isSetDamaged)
        {
            _context.WithholdFromMeasurements(_setPosition, samples);
        }

        if (_sink is null)
        {
            // DSD: the unit is the byte of eight samples of one channel, so the rate is the bit rate over 8 (the stream's rate times its rate step).
            int rate = _isDsd ? (int)Math.Min(int.MaxValue, (long)_sampleRate << _dsdShift) : _sampleRate;
            _sink = _context.DeclareOutput(new PcmFormat(rate, _channels, _isDsd ? 8 : _isFloat ? 32 : _bytesPerSample * 8, _isDsd ? SampleFormat.Dsd : _isFloat ? SampleFormat.Float32 : SampleFormat.Integer)
            {
                ChannelLayout = ChannelLayouts.FromWaveMask(_channelInfo?.Mask ?? (uint)(0x5 - Math.Min(_channels, 2)), _channels),
            });
        }

        _sink.Write(_isDsd
            ? PcmBlock.FromDsd(_setPosition, samples, _channels, samples, planes)
            : _isFloat
                ? new PcmBlock(_setPosition, samples, _channels, samples, System.Runtime.InteropServices.MemoryMarshal.Cast<int, float>(planes))
                : new PcmBlock(_setPosition, samples, _channels, samples, planes));

        // The MD5 sits in the last block, so every set is hashed as it comes; a lossy stream has no MD5 to compare.
        if (!_context.Setup.IsLossy && !_sawHybrid)
        {
            _digest ??= new AudioDigest(_channels, _bytesPerSample, _qmode, _isDsd, UsesReordering() ? _reordering : null);
            _digest.Append(planes, samples);
        }

        return samples;
    }

    private bool UsesReordering() => (_qmode & AudioDigest.QmodeReorderedChannels) != 0 && _reordering is not null && _layoutChannels <= _channels;

    // A set that does not end: its samples are missing from the stream.
    private void Abandon()
    {
        if (_inSet)
        {
            _inSet = false;
            _isDigestIncomplete = true;
        }
    }

    public IReadOnlyList<ChecksumResult> Finish(DecodeEnd end)
    {
        Abandon();
        _outOfRange.Report(_context, "wavpack.sample-out-of-range", _bytesPerSample * 8, "the bytes per sample hold", "block");
        var results = new List<ChecksumResult> { new(ChecksumNames.BlockCrc, _crcChecked, _crcFailed) };
        if (_extraChecked > 0)
        {
            results.Add(new ChecksumResult(ChecksumNames.ExtraCrc, _extraChecked, _extraFailed));
        }

        if (_storedMd5 is not { } stored)
        {
            return results;
        }

        if (_isOversizeSeen)
        {
            _context.AddFinding(Severity.Info, "wavpack.md5-set-too-large",
                $"The set of blocks at sample {Counts.Number(_oversizeIndex)} holds more samples over all its channels than the {Counts.Number(MaxSetSamples)} the decoder keeps at once, so its blocks were decoded one at a time and their CRCs compared, and the MD5 of the audio is not compared.",
                _md5Node);
        }

        if (_context.Setup.IsLossy || _sawHybrid)
        {
            if (end.IsComplete)
            {
                _context.AddFinding(Severity.Info, "wavpack.md5-needs-correction-file",
                    _correctedBlocks > 0
                        ? $"The file stores the MD5 of the lossless audio, but {Counts.Of(_uncorrectedBlocks, "hybrid block", "hybrid blocks")} of its {Counts.Of(_correctedBlocks + _uncorrectedBlocks, "hybrid block", "hybrid blocks")} {Counts.Agree(_uncorrectedBlocks, "was", "were")} decoded without a correction block (the correction file (.wvc) has none that matches {(_uncorrectedBlocks == 1 ? "it" : "them")}, or one that fails its checksum), so the stream does not decode to the lossless audio and the MD5 is not compared."
                        : "The file stores the MD5 of the lossless audio, which this stream does not decode to (a hybrid file without its correction file (.wvc), or blocks that drop bits), so it is not compared.", _md5Node);
            }

            return results;
        }

        if (!end.IsComplete || _isDigestIncomplete || _digest is null)
        {
            return results;
        }

        Span<byte> computed = stackalloc byte[Md5.HashLength];
        _digest.Finish(computed);
        bool matches = computed.SequenceEqual(stored);
        if (!matches)
        {
            _context.AddFinding(Severity.Warning, "wavpack.md5-mismatch",
                $"The MD5 of the decoded audio is {Convert.ToHexStringLower(computed)}, but the file stores {Convert.ToHexStringLower(stored)}: the audio differs from what the encoder read.", _md5Node);
        }

        results.Add(new ChecksumResult(ChecksumNames.Md5, 1, matches ? 0 : 1));
        return results;
    }
}
