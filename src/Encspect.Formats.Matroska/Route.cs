using System.Globalization;
using System.IO.Compression;
using Encspect.Core;

namespace Encspect.Formats.Matroska;

internal sealed partial class FileReader
{
    // Inflated frames larger than this are not read: a codec packet is far smaller (an Opus packet is under 61,296 bytes,
    // RFC 6716 section 3.4), and a larger limit lets a few bytes of zlib stand for a thousandfold of memory and time.
    private const int MaxInflated = 1 << 20;

    // A CodecPrivate larger than this is not read, inflated or not (a Vorbis comment header with pictures can be large).
    private const int MaxCodecPrivate = 1 << 26;

    // Encodings of a part of a track that are undone, one after the other, for every frame; real files have one.
    private const int MaxEncodingSteps = 16;

    private void RouteTracks(SegmentState segment)
    {
        PrepareWriterClaims(segment);
        segment.BlocksByTrack = IndexBlocks(segment);
        foreach (TrackInfo track in segment.Tracks)
        {
            string label = track.Number is { } n ? $"Track {n}" : "A track without a number";
            if (!track.IsAudio)
            {
                string kind = Values.TrackTypeName(track.Type ?? 0) ?? "of an unknown type";
                _findings.AddNow(Severity.Info, "matroska.track-not-analyzed",
                    $"{label} is {(track.Type is null ? "of no stated type" : kind == "of an unknown type" ? kind : $"a {kind} track")}{(track.CodecId is null ? string.Empty : $" ({track.CodecId})")}, which is read at container level only: its blocks are reported as they are.", track.Node);
                continue;
            }

            // The audio tracks of a Segment play together, and so do the streams of one track that the codec parser reports as playing together
            // (the independent substreams of E-AC-3). Streams of one track that follow one another are not marked: no one number says that they
            // follow each other and play beside the other tracks.
            int streamsBefore = _context.Streams.Count;
            RouteAudio(segment, track, label);
            List<StreamInfo> made = [.. _context.Streams.Skip(streamsBefore)];
            bool isTogether = made.Count == 1 || (made.Count > 1 && made[0].PlaybackGroup is not null && made.All(s => s.PlaybackGroup == made[0].PlaybackGroup));
            foreach (StreamInfo original in made)
            {
                StreamInfo stream = original;
                // A codec parser that finds no tag to put a Writer in (an Opus track has no comment packet) names no writer: the claims of the
                // Segment and the file's tags are weighed here.
                if (made.Count == 1 && stream.Writer is null && stream.Nodes.Count > 0 && Codecs.WriterKind(track.CodecId ?? string.Empty, track.AcmRoute) is { } kind)
                {
                    Node? writer = ResolveWriter(segment, stream.Nodes[0], kind, NameOf(track) ?? kind);
                    (string? writerName, Confidence? writerConfidence) = ClaimRoles.Resolved(writer);
                    stream = stream with { Writer = writerName, WriterConfidence = writerConfidence };
                }

                _context.UpdateStream(original, WithStated(segment, track, stream) with { PlaybackGroup = isTogether ? segment.Number : null });
            }
        }

        segment.BlocksByTrack = null;
    }

    // The records of the blocks of each audio track the Segment's Tracks describe, in file order.
    private Dictionary<ulong, List<int>> IndexBlocks(SegmentState segment)
    {
        var index = new Dictionary<ulong, List<int>>();
        foreach (TrackInfo track in segment.Tracks)
        {
            if (track.IsAudio && track.Number is { } number)
            {
                index.TryAdd(number, []);
            }
        }

        if (index.Count == 0)
        {
            return index;
        }

        ChunkedList<BlockRecord> blocks = segment.Records.Blocks;
        List<int>? last = null;
        uint lastTrack = 0;
        for (int i = 0; i < blocks.Count; i++)
        {
            if (i % 4096 == 0)
            {
                _context.CancellationToken.ThrowIfCancellationRequested();
            }

            uint number = blocks[i].Track;
            if (last is null || number != lastTrack)
            {
                lastTrack = number;
                index.TryGetValue(number, out last);
            }

            last?.Add(i);
        }

        return index;
    }

    // The Segment's WritingApp and MuxingApp (RFC 9559, sections 5.1.2.14 and 5.1.2.13: "Writing application", "Muxing application or library") are
    // claims of the writer role (a "Lavc" encoder ID takes the encoder role, ClaimRoles.Of), WritingApp first so that on a tie the application
    // that wrote this file outweighs the library that muxed it. They belong to the Segment (each has its own Info) and reach the codec parsers of
    // its tracks through the route's claims, never through the file's, so no other Segment sees them.
    // - A MuxingApp that names the Matroska libraries (mkvtoolnix writes "libebml v1.4.5 + libmatroska v1.7.1") or libavformat's muxer version
    //   ("Lavf60.16.100": ffmpeg always writes it as the MuxingApp and writes the encoding_tool metadata, when there is any, as the WritingApp)
    //   under the WritingApp of other software is the library under the application that uses it and never conflicts with it: the codec parsers do
    //   not get it, and the container's own Writer node holds it as evidence.
    // - A MuxingApp and a WritingApp that name different software are one finding per Segment (not one per track); the codec parsers then
    //   get the WritingApp alone.
    private void PrepareWriterClaims(SegmentState segment)
    {
        EncoderClaim? writing = segment.WritingApp is { } w && segment.WritingAppNode is { } wn && !string.IsNullOrWhiteSpace(w)
            ? new EncoderClaim(w, wn, "Segment WritingApp element", ClaimRoles.Of(ClaimRole.Writer, w)) : null;
        EncoderClaim? muxing = segment.MuxingApp is { } m && segment.MuxingAppNode is { } mn && !string.IsNullOrWhiteSpace(m)
            ? new EncoderClaim(m, mn, "Segment MuxingApp element", ClaimRoles.Of(ClaimRole.Writer, m)) : null;
        segment.OwnClaims.AddRange(new[] { writing, muxing }.OfType<EncoderClaim>());
        if (writing is null || muxing is null)
        {
            segment.StreamClaims.AddRange(segment.OwnClaims);
            return;
        }

        bool isLibrary = IsMuxingLibrary(segment, muxing.Text);
        bool differs = writing.Role == ClaimRole.Writer && muxing.Role == ClaimRole.Writer && !isLibrary && ClaimRoles.FamilyOf(writing.Text) != ClaimRoles.FamilyOf(muxing.Text);
        segment.StreamClaims.Add(writing);
        if (differs)
        {
            _findings.AddNow(Severity.Info, "matroska.writer-claim-differs",
                WriterDetection.Disagreement(muxing, muxing.Text.Trim(), $"the {writing.Description} names \"{ClaimRoles.WriterName(writing.Text)}\""), muxing.Source);
        }
        else if (!isLibrary)
        {
            segment.StreamClaims.Add(muxing);
        }
    }

    private static bool IsMatroskaLibrary(string text) => text.StartsWith("libebml", StringComparison.Ordinal) || text.StartsWith("libmatroska", StringComparison.Ordinal);

    // Whether a text is the library under the Segment's WritingApp: the Matroska libraries, or the Segment's MuxingApp where it is libavformat's
    // muxer version under the WritingApp of other software (a tag that holds the same text is not). The WritingApp is the one that counts as the writer (see PrepareWriterClaims).
    private static bool IsMuxingLibrary(SegmentState segment, string text) =>
        IsMatroskaLibrary(text) || (text == segment.MuxingApp && ClaimRoles.IsMuxerVersion(text) && segment.WritingApp is { } writing && !string.IsNullOrWhiteSpace(writing)
            && ClaimRoles.FamilyOf(writing) != ClaimRoles.FamilyOf(text));

    // The family of a library MuxingApp is its WritingApp's: the application uses the library.
    private static string FamilyIn(SegmentState segment, string text) =>
        IsMuxingLibrary(segment, text) && segment.WritingApp is { } writing && !string.IsNullOrWhiteSpace(writing) ? ClaimRoles.FamilyOf(writing) : ClaimRoles.FamilyOf(text);

    // The name of the track's coding: the A_MS/ACM track's is the WAVEFORMATEX format tag's, else the codec ID's.
    private static string? NameOf(TrackInfo track) => track.AcmName ?? Codecs.NameOf(track.CodecId ?? string.Empty);

    // What the WAVEFORMATEX in an A_MS/ACM track's CodecPrivate gives the route: the structure with its nodes, and the codec parser its coding goes to.
    private sealed record AcmTrack(WaveFormatEx Format, MappedBytes Data, Node Wave, Node? Specific, string? Route);

    // Reads the CodecPrivate of an A_MS/ACM track as a WAVEFORMATEX and shows it, then routes by its format tag (or, for the extensible form, the tag
    // or named GUID of its sub-format) to the codec parsers WAV routes to, and for the Windows Media Audio tags those ASF routes to. Null, with the finding,
    // where there is no structure to route by: the coding is then unknown and the track is reported from its TrackEntry.
    private AcmTrack? ReadAcm(TrackInfo track, string label, EncodingPlan plan, Node anchor)
    {
        Node where = track.CodecPrivateNode ?? anchor;
        if (track.CodecPrivateOffset < 0 || track.CodecPrivateLength == 0)
        {
            _findings.AddNow(Severity.Warning, "matroska.codec-private-missing",
                $"{label} is coded as {Codecs.NameOf(Codecs.Acm)} but has no CodecPrivate, which holds its WAVEFORMATEX (draft-ietf-cellar-codec, section 3.4); its coding is unknown, so its frames cannot be analyzed.", anchor);
            return null;
        }

        if (plan.Private.Describe() is { } privateProblem)
        {
            _findings.AddNow(Severity.Info, plan.Private.IsEncrypted ? "matroska.codec-private-encrypted" : "matroska.codec-private-not-read",
                $"The CodecPrivate of {label} ({Codecs.Acm}) {privateProblem}, so its coding is unknown and its frames cannot be analyzed.", where);
            return null;
        }

        if (track.CodecPrivateLength > MaxCodecPrivate)
        {
            return null;
        }

        MappedBytes data;
        try
        {
            data = plan.Private.Decoder is not { } decoder
                ? new MappedBytes(ReadAt(track.CodecPrivateOffset, (int)track.CodecPrivateLength), track.CodecPrivateOffset)
                : decoder.Decode(ReadAt(track.CodecPrivateOffset, (int)track.CodecPrivateLength), track.CodecPrivateOffset, this);
        }
        catch (InvalidDataException ex)
        {
            _findings.AddNow(Severity.Warning, "matroska.codec-private-invalid",
                $"The CodecPrivate of {label} cannot be read back from its ContentEncodings (RFC 9559, section 5.1.4.1.31): {ex.Message} Its frames cannot be analyzed.", where);
            return null;
        }

        if (WaveFormatEx.Read(data.Span) is not { } format)
        {
            _findings.AddNow(Severity.Warning, "matroska.codec-private-invalid",
                $"The CodecPrivate of {label} holds {Counts.Of(data.Length, "byte", "bytes")}, too few for a WAVEFORMATEX ({Counts.Number(WaveFormatEx.FixedSize)} bytes); its coding is unknown, so its frames cannot be analyzed.", where);
            return null;
        }

        Node wave = format.AddNodes(where, data, out Node? specific);
        if (format.IsDataCut)
        {
            _findings.AddNow(Severity.Warning, "matroska.codec-private-invalid",
                $"The WAVEFORMATEX of {label} states {Counts.Of(format.StatedExtraSize ?? 0, "byte", "bytes")} of codec-specific data, but {Counts.Number(format.HeldExtraSize)} follow; they are read as far as they go.",
                wave.Children.FirstOrDefault(c => c.Name == "Codec Specific Data Size") ?? wave);
        }
        else if (format.Tag == WaveFormatRoutes.Extensible && format.SubFormat is null)
        {
            _findings.AddNow(Severity.Warning, "matroska.codec-private-invalid",
                $"The WAVEFORMATEX of {label} has the extensible format tag 0xFFFE, which needs a codec-specific data size of {WaveFormatEx.ExtensionSize} or more for the valid bits, the channel mask and the sub-format (it states {(format.StatedExtraSize is { } stated ? Counts.Of(stated, "byte", "bytes") : "none")}), so its coding is unknown.",
                wave.Children.FirstOrDefault(c => c.Name == "Format Tag") ?? wave);
        }

        track.AcmName = format.CodingName is null or "unknown" or "extensible" ? null : format.CodingName;
        string? route = format.CodecId;
        track.AcmRoute = route;
        if (track.HasAudio)
        {
            // Matroska's specifications do not say which of the two wins; the report follows the coding's parser: the structure for the codings read from it, the
            // frames for the ones whose frames state their own figures, the Audio element for a track no parser reads.
            string used = route is null ? "the track is reported with the Audio element's figures"
                : route == Codecs.PcmSamples || route.StartsWith("wma", StringComparison.Ordinal) ? "the stream is reported with the WAVEFORMATEX's figures"
                : "the stream is reported with the figures of its frames";
            if ((ulong)format.Channels != (track.Channels ?? 1))
            {
                _findings.AddNow(Severity.Warning, "matroska.waveformat-differs",
                    $"{label} states {Counts.Of(track.Channels ?? 1, "channel", "channels")} in its Audio element, but its WAVEFORMATEX states {Counts.Number(format.Channels)}; {used}.", wave.Children.First(c => c.Name == "Channels"));
            }

            double? stated = track.SamplingFrequency is { } rate && Codecs.IsRate(rate) ? rate
                : track.OutputSamplingFrequency is { } output && Codecs.IsRate(output) ? output : null;
            if (stated is { } statedRate && format.SampleRate != RoundedRate(track.SamplingFrequency) && format.SampleRate != RoundedRate(track.OutputSamplingFrequency))
            {
                _findings.AddNow(Severity.Warning, "matroska.waveformat-differs",
                    $"{label} states a sampling frequency of {Values.Frequency(statedRate)} Hz in its Audio element, but its WAVEFORMATEX states {Counts.Number(format.SampleRate)} Hz; {used}.", wave.Children.First(c => c.Name == "Samples per Second"));
            }
        }

        return new AcmTrack(format, data, wave, specific, route);
    }

    // The configuration of an A_MS/ACM track's codec parser: the Windows Media Audio parsers are given the WAVEFORMATEX and the codec-specific data after it, as
    // ASF gives them; the others take their frames alone (AC-3 would read the structure's extra bytes as a dac3 or dec3 box).
    private static CodecConfiguration? AcmConfiguration(AcmTrack acm, bool areFramesEncrypted, double seconds, double span, bool isAudioMissingAtEnd)
    {
        if (acm.Route is not ("wma" or "wma-pro" or "wma-lossless" or "wma-voice"))
        {
            return null;
        }

        return new CodecConfiguration(acm.Data.Slice(acm.Format.DataStart, acm.Format.DataLength), acm.Specific ?? acm.Wave)
        {
            Format = acm.Format.ToAudioFormat(),
            IsAudioMissingAtEnd = isAudioMissingAtEnd,
            AreSamplesEncrypted = areFramesEncrypted,
            Duration = seconds > 0 ? seconds : null,
            SpanSamples = acm.Format.ToAudioFormat().SampleRate is > 0 and var rate && span > 0 && span * rate < long.MaxValue ? (long)Math.Floor((span * rate) + 0.5) : null,
        };
    }

    private void RouteAudio(SegmentState segment, TrackInfo track, string label)
    {
        TrackStatistics statistics = track.Statistics;
        string codecId = track.CodecId ?? string.Empty;
        string? codec = Codecs.RouteOf(codecId);
        Node anchor = track.CodecIdNode ?? track.Node;
        EncodingPlan plan = PlanOf(track);
        if (statistics.Frames == 0)
        {
            _findings.AddNow(Severity.Info, "matroska.track-empty", $"{label} ({(codecId.Length == 0 ? "no codec ID" : codecId)}) has no block with frames, so there is nothing to analyze.", track.Node);
            if (plan.Protection is not null)
            {
                AddContainerStream(segment, track, null, plan.Protection);
            }

            return;
        }

        if (plan.IsAmbiguous)
        {
            _findings.AddNow(Severity.Info, "matroska.track-encoding-not-read",
                $"{label} ({codecId}) has ContentEncodings that share a ContentEncodingOrder, so they cannot be ordered and none is trusted: its frames and its CodecPrivate are not read, so its frames cannot be analyzed.",
                track.Encodings.FirstOrDefault()?.Node ?? track.Node);
            AddContainerStream(segment, track, null, plan.Protection, isUnordered: true);
            return;
        }

        AcmTrack? acm = null;
        if (codecId == Codecs.Acm)
        {
            acm = ReadAcm(track, label, plan, anchor);
            if (acm is null)
            {
                AddContainerStream(segment, track, null, plan.Protection);
                return;
            }

            codec = acm.Route;
        }

        bool areFramesEncrypted = plan.Frames.IsEncrypted;
        string? problem = plan.Frames.Describe();
        // Vorbis, Opus and FLAC cannot be set up without their CodecPrivate.
        bool needsCodecPrivate = codec is "vorbis" or "opus" or "flac";
        // The parsers of these codecs take frames put together from stripped or inflated bytes; the others place their nodes at contiguous file bytes.
        // These parsers place their nodes in the file bytes a frame is made of, so frames with bytes put back (header stripping) go to them mapped to the file.
        bool mapsStripped = codec is "mpeg-audio" or "ac-3" or "e-ac-3" or "dts" or "aac" && plan.Frames.IsStrippingOnly;
        bool takesTransformedFrames = needsCodecPrivate || mapsStripped;
        if (problem is null && plan.Frames.Steps.Count > 0 && codec is not null && !takesTransformedFrames)
        {
            // The AAC, AC-3, DTS and MPEG audio parsers place their nodes at the offsets of contiguous file bytes, which frames put together from
            // stripped or inflated bytes do not have.
            problem = $"stores its frames with {plan.Frames.Kinds}, which the {NameOf(track)} parser cannot map back to the bytes of the file";
        }

        if (problem is not null)
        {
            _findings.AddNow(Severity.Info, areFramesEncrypted ? "matroska.track-encrypted" : "matroska.track-encoding-not-read",
                $"{label} ({codecId}) {problem}, so its frames cannot be analyzed.", track.Encodings.FirstOrDefault()?.Node ?? track.Node);
            if (!areFramesEncrypted || codec is null)
            {
                AddContainerStream(segment, track, null, plan.Protection);
                return;
            }
        }
        else if (codec is null)
        {
            _findings.AddNow(Severity.Info, "matroska.codec-not-analyzed",
                acm is not null ? $"{label} is coded as {NameOf(track)} ({codecId}, format tag 0x{acm.Format.CodingTag:X4}), whose frames are not analyzed yet; the track is reported from its TrackEntry."
                : Codecs.NameOf(codecId) is { } name
                    ? $"{label} is coded as {name} ({codecId}), whose frames are not analyzed yet; the track is reported from its TrackEntry."
                    : $"{label} has the codec ID \"{codecId}\", which the Matroska codec mapping does not define for audio, so its frames are not analyzed.",
                anchor);
            AddContainerStream(segment, track, null, plan.Protection);
            return;
        }

        MappedBytes? privateData = null;
        bool hasPrivate = track.CodecPrivateOffset >= 0 && track.CodecPrivateLength > 0;

        // The codec mapping defines a CodecPrivate for A_AAC, A_VORBIS, A_OPUS, A_FLAC (the marker and metadata blocks), A_WAVPACK4 (the stream version), A_ALAC (whose private data is ALAC's magic cookie) and A_TTA1 (the TTA header) only (A_OPUS/EXPERIMENTAL, which the mapping does not list, is read as A_OPUS; draft-ietf-cellar-codec, section 3.4: "Initialization: none" for the rest,
        // the legacy A_AAC/MPEG2/* and A_AAC/MPEG4/* IDs included, whose configuration comes from the ID), so no other codec ID is handed one, whatever its coding.
        if (hasPrivate && acm is null && !(codec is "vorbis" or "opus" or "alac" or "tta" or "flac" or "wavpack" || codecId == "A_AAC"))
        {
            _findings.AddNow(Severity.Info, "matroska.codec-private-unexpected",
                $"{label} ({codecId}) has a CodecPrivate, which the codec mapping does not define for it (draft-ietf-cellar-codec, section 3.4), so it is not handed to the codec parser.",
                track.CodecPrivateNode ?? anchor);
            hasPrivate = false;
        }

        if (hasPrivate && plan.Private.Describe() is { } privateProblem)
        {
            // The frames of a track whose CodecPrivate is encrypted may be in the clear (scope 1 alone), but the setup of their codec is not.
            string consequence = needsCodecPrivate ? "the setup of its codec is unavailable and its frames cannot be analyzed"
                : areFramesEncrypted ? "the configuration of its codec is unavailable and no codec parser reads the track"
                : "its codec parser is given no configuration";
            _findings.AddNow(Severity.Info, plan.Private.IsEncrypted ? "matroska.codec-private-encrypted" : "matroska.codec-private-not-read",
                $"The CodecPrivate of {label} ({codecId}) {privateProblem}, so {consequence}.",
                track.CodecPrivateNode ?? anchor);
            if (needsCodecPrivate)
            {
                AddContainerStream(segment, track, null, plan.Protection);
                return;
            }
        }
        else if (hasPrivate && track.CodecPrivateLength <= MaxCodecPrivate)
        {
            try
            {
                privateData = plan.Private.Decoder is not { } privateDecoder
                    ? new MappedBytes(ReadAt(track.CodecPrivateOffset, (int)track.CodecPrivateLength), track.CodecPrivateOffset)
                    : privateDecoder.Decode(ReadAt(track.CodecPrivateOffset, (int)track.CodecPrivateLength), track.CodecPrivateOffset, this);
            }
            catch (InvalidDataException ex)
            {
                _findings.AddNow(Severity.Warning, "matroska.codec-private-invalid",
                    $"The CodecPrivate of {label} cannot be read back from its ContentEncodings (RFC 9559, section 5.1.4.1.31): {ex.Message} Its frames cannot be analyzed.", track.CodecPrivateNode ?? anchor);
                AddContainerStream(segment, track, null, plan.Protection);
                return;
            }
        }

        // The legacy AAC IDs carry no CodecPrivate ("Initialization: none", draft-ietf-cellar-codec, section 3.4.2): the AudioSpecificConfig is
        // worked out from the ID and the Audio element following ISO/IEC 14496-3, and mapped to the CodecID that gives its values.
        Node? configurationNode = track.CodecPrivateNode;
        if (privateData is null && codec == "aac" && track.CodecIdNode is { } idNode
            && Codecs.LegacyAacConfig(codecId, track.SamplingFrequency, track.OutputSamplingFrequency, track.Channels) is { } synthesized)
        {
            privateData = MappedBytes.Opaque(synthesized, idNode.Offset, idNode.Offset + idNode.Length);
            configurationNode = idNode;
        }

        List<MappedBytes> headers = [];
        MappedBytes? flacTrailing = null;
        if (codec is "vorbis" or "opus" or "flac")
        {
            if (privateData is null)
            {
                _findings.AddNow(Severity.Warning, "matroska.codec-private-missing",
                    $"{label} is coded as {Codecs.NameOf(codecId)} but has no CodecPrivate, which holds its {(codec == "vorbis" ? "three headers" : codec == "flac" ? "marker and metadata blocks" : "identification header")} (draft-ietf-cellar-codec, section 3.4); its frames cannot be analyzed.", anchor);
                AddContainerStream(segment, track, null, plan.Protection);
                return;
            }

            if (codec == "opus")
            {
                headers.Add(privateData);
            }
            else if (codec == "flac")
            {
                if (!TryFlacHeaders(privateData, headers, out flacTrailing, out string? flacWhy))
                {
                    _findings.AddNow(Severity.Warning, "matroska.codec-private-invalid",
                        $"The CodecPrivate of {label} does not hold the \"fLaC\" marker and the metadata blocks the codec mapping gives it (draft-ietf-cellar-codec, section 3.4): it {flacWhy}. Its frames cannot be analyzed.", track.CodecPrivateNode ?? anchor);
                    AddContainerStream(segment, track, null, plan.Protection);
                    return;
                }
            }
            else if (!TryUnlaceVorbisHeaders(privateData, headers, out string? why))
            {
                _findings.AddNow(Severity.Warning, "matroska.codec-private-invalid",
                    $"The CodecPrivate of {label} does not hold the three Xiph-laced Vorbis headers the codec mapping gives it (draft-ietf-cellar-codec, section 3.4): it {why}. Its frames cannot be analyzed.", track.CodecPrivateNode ?? anchor);
                AddContainerStream(segment, track, null, plan.Protection);
                return;
            }
        }

        // Encrypted frames give the codec parser no length to count, so the container's timing stands in, as in MP4's RouteEncrypted.
        double seconds = areFramesEncrypted ? EncryptedDuration(segment, track, privateData) : 0;
        CodecConfiguration? configuration = acm is not null ? AcmConfiguration(acm, areFramesEncrypted, seconds, ContainerDuration(segment, track), segment.IsAudioMissingAtEnd)
            : privateData is not null && configurationNode is { } privateNode
            ? new CodecConfiguration(privateData, privateNode)
            {
                Delay = track.CodecDelayNode is null ? null : track.CodecDelay / 1e9,
                DiscardPadding = DiscardOf(segment, track) is > 0 and var padding ? padding : null,
                DiscardPaddingFrames = DiscardOf(segment, track) > 0 && track.Number is { } discardNumber && segment.DiscardPaddings.TryGetValue((uint)discardNumber, out (long Padding, int Block) carrier)
                    ? Math.Max(1, (int)segment.Records.Blocks[carrier.Block].Frames) : null,
                AreSamplesEncrypted = areFramesEncrypted,
                Duration = seconds > 0 ? seconds : null,
            }
            : null;
        if (areFramesEncrypted && configuration is null)
        {
            AddContainerStream(segment, track, null, plan.Protection);
            return;
        }

        // PCM has no CodecPrivate; the Audio element says how its samples are laid out (an A_MS/ACM track's WAVEFORMATEX does).
        PcmCoding? pcm = null;
        string pcmWhy;
        if (codec == Codecs.PcmSamples)
        {
            pcm = acm is not null ? Codecs.PcmOf(acm.Format, out pcmWhy) : Codecs.PcmOf(codecId, track.BitDepth, track.Channels, track.SamplingFrequency, out pcmWhy);
            if (pcm is null)
            {
                _findings.AddNow(Severity.Warning, "matroska.pcm-layout-not-read",
                    $"{label} ({codecId}) {pcmWhy}, so its samples cannot be read.", acm?.Wave ?? track.AudioNode ?? anchor);
                AddContainerStream(segment, track, null, plan.Protection);
                return;
            }
        }

        // A TTA frame carries no figures of its own: the mapping takes them from the TrackEntry (SamplingFrequency, Channels and BitDepth), whether or
        // not a CodecPrivate holds the header too. Muxers write none (FFmpeg's, mkvmerge), so the figures also stand in for it.
        if (codec == "tta" && track.SamplingFrequency is { } ttaRate && Codecs.IsRate(ttaRate) && ttaRate <= int.MaxValue
            && (track.Channels ?? 1) is > 0 and <= int.MaxValue && track.BitDepth is > 0 and <= int.MaxValue)
        {
            // Channels defaults to 1 (RFC 9559, section 5.1.4.1.29.3): mkvmerge leaves it out of a mono track.
            var format = new AudioFormat(0, (int)(track.Channels ?? 1), (int)ttaRate, 0, 0, (int)track.BitDepth.Value);

            // The segment's Duration (RFC 9559, section 5.1.2.4) gives the decoder the last frame's samples where no header states the stream's.
            double length = segment.Duration is { } ticks ? ticks * segment.TimestampScale / 1e9 : 0;
            long? samples = length > 0 && length * ttaRate < long.MaxValue ? (long)Math.Floor((length * ttaRate) + 0.5) : null;
            configuration = configuration is not null
                ? configuration with { Format = format, DurationSamples = samples }
                : new CodecConfiguration(MappedBytes.Opaque(ReadOnlyMemory<byte>.Empty, track.Node.Offset, track.Node.Offset), track.Node) { Format = format, DurationSamples = samples };
        }

        string prefix = _segments.Count > 1 ? $"Segment {segment.Number} " : string.Empty;

        // The headers handed over as packets (Vorbis, Opus) lie in the CodecPrivate, which comes before the first frame in a well-ordered
        // file and may come after the last in a damaged one.
        long first = statistics.FirstOffset;
        long last = statistics.LastEnd;
        foreach (MappedBytes header in headers)
        {
            first = Math.Min(first, header.FileStart);
            last = Math.Max(last, header.FileEnd);
        }

        // Stripped bytes put back come from the ContentCompSettings, which the frames' nodes (and the nodes that span them) lie in as well.
        if (mapsStripped)
        {
            foreach (Step step in plan.Frames.Steps.Where(x => x.Offset >= 0 && x.Prefix.Length > 0))
            {
                first = Math.Min(first, step.Offset);
                last = Math.Max(last, step.Offset + step.Prefix.Length);
            }
        }

        // The FLAC parser also describes the marker in front of the headers, and the route the bytes after the last block.
        if (codec == "flac" && privateData is not null)
        {
            first = Math.Min(first, privateData.FileStart);
            last = Math.Max(last, privateData.FileEnd);
        }

        var node = new Node($"{prefix}Track {track.Number} Frames", first, Math.Max(0, last - first),
            areFramesEncrypted ? NodeValue.Text("frames not read: encrypted") : NodeValue.Integer(statistics.Frames, "frames", "frame"))
        {
            Description = areFramesEncrypted ? Explain.TrackFramesEncrypted : Explain.TrackFrames,
            Topic = areFramesEncrypted ? Topics.ContentEncryption : codec == Codecs.PcmSamples ? Topics.PcmInMatroska : Topics.Tracks,
        };
        _file.Add(node);
        if (flacTrailing is not null)
        {
            var trailingNode = Node.FromMapped("Trailing CodecPrivate Data", flacTrailing, 0, flacTrailing.Length, NodeValue.Integer(flacTrailing.Length, "bytes"), description: Explain.CodecPrivateTrailing);
            node.Add(trailingNode);
            int trailingLength = flacTrailing.Length;
            _findings.AddNow(Severity.Warning, "matroska.codec-private-trailing",
                $"The CodecPrivate of {label} holds {Counts.Of(trailingLength, "byte", "bytes")} after the metadata block that has the last-block flag, which the codec mapping does not define (draft-ietf-cellar-codec, section 3.4); they are not read as metadata.", trailingNode);
        }

        // Ciphertext is no valid coding: the codec parser gets the clear configuration (and the headers that come from it) and no frame.
        int streamsBefore = _context.Streams.Count;
        IEnumerable<MappedBytes> packets = areFramesEncrypted ? headers : Packets(segment, track, segment.BlocksByTrack?.GetValueOrDefault(track.Number ?? 0), headers, plan.Frames.Decoder?.WithMapping(mapsStripped));
        if (codec == "mpeg-audio")
        {
            // The MPEG audio parser keeps the packets' ranges and reads them again from the file.
            configuration = (configuration ?? new CodecConfiguration(MappedBytes.Opaque(ReadOnlyMemory<byte>.Empty, node.Offset, node.Offset), node)) with { Source = _context.Reader };
        }

        if (pcm is not null)
        {
            // Channels defaults to 1 (RFC 9559, section 5.1.4.1.29.3). The frames' bytes are counted without reading them.
            configuration = new CodecConfiguration(MappedBytes.Opaque(ReadOnlyMemory<byte>.Empty, node.Offset, node.Offset), node)
            {
                Pcm = pcm,
                Format = acm is not null ? acm.Format.ToAudioFormat() with { BitsPerSample = pcm.ContainerBits } : new AudioFormat(0, (int)(track.Channels ?? 1), pcm.SampleRate, 0, 0, pcm.ContainerBits),
                DataBytes = statistics.Bytes,
            };
        }

        bool routed = _context.ParsePackets(codec, node, packets, configuration, segment.StreamClaims);
        if (!routed)
        {
            _findings.AddNow(Severity.Info, "matroska.codec-not-analyzed",
                $"{label} is coded as {Codecs.NameOf(codecId)} ({codecId}), but the analyzer has no parser for the {codec} coding.", anchor);
        }

        List<StreamInfo> added = [.. _context.Streams.Skip(streamsBefore)];
        if (added.Count == 0)
        {
            AddContainerStream(segment, track, node, plan.Protection, privateData);
        }
        else
        {
            foreach (StreamInfo stream in added)
            {
                StreamInfo updated = stream with { Protection = plan.Protection ?? stream.Protection };
                // TTA frames without the header (no CodecPrivate) state no sample count, so the container's timing stands in for it.
                double timed = areFramesEncrypted ? seconds : codec == "tta" ? ContainerDuration(segment, track) : 0;
                if ((areFramesEncrypted || codec == "tta") && stream.Duration <= 0 && timed > 0)
                {
                    updated = updated with
                    {
                        Duration = timed,
                        Samples = (long)Math.Round(timed * stream.SampleRate),
                        AverageBitrate = statistics.Bytes * 8 / ContainerDuration(segment, track) / 1000,
                    };
                }

                if (updated != stream)
                {
                    _context.UpdateStream(stream, updated);
                }
            }

            // The container's own figure: the length its blocks' timestamps give, at the stream's output rate, without the CodecDelay or the DiscardPadding
            // (those are the codec parsers' trims, which `Samples` has dropped and this figure has not).
            if (added.Count == 1 && ContainerDuration(segment, track) is > 0 and var length)
            {
                ContainerLength.AddDuration(node, (name, value, description) => new Node(name, node.Offset, node.Length, value) { Description = description, Topic = Topics.Tracks },
                    length, added[0].SampleRate, Explain.ContainerSamples, Explain.ContainerDuration);
            }

            // The PCM and Windows Media Audio parsers take their figures from the WAVEFORMATEX, so a disagreement with the Audio element is already
            // matroska.waveformat-differs; the other codecs' frames state figures of their own, which are compared as for any track.
            if (acm is null || !(codec == Codecs.PcmSamples || codec.StartsWith("wma", StringComparison.Ordinal)))
            {
                CompareStreams(track, label, codec, added);
            }
        }
    }

    // The CodecPrivate of A_FLAC (draft-ietf-cellar-codec, section 3.4): the "fLaC" marker and the metadata blocks, each a 4-byte header and its data, the last
    // with the last-block flag. Each block is handed over as a header packet, as Ogg's header packets are; a block the data cuts short is handed over as it is.
    private static bool TryFlacHeaders(MappedBytes data, List<MappedBytes> headers, out MappedBytes? trailing, out string? why)
    {
        why = null;
        trailing = null;
        ReadOnlySpan<byte> span = data.Span;
        if (span.Length < 8 || !span[..4].SequenceEqual("fLaC"u8))
        {
            why = span.Length < 8 ? "is shorter than a marker and a block header" : "does not start with the marker";
            return false;
        }

        int position = 4;
        while (span.Length - position >= 4)
        {
            int length = (span[position + 1] << 16) | (span[position + 2] << 8) | span[position + 3];
            int size = (int)Math.Min(4L + length, span.Length - position);
            headers.Add(data.Slice(position, size));
            if ((span[position] & 0x80) != 0)
            {
                // Bytes after the block with the last-block flag are not metadata: the route names them.
                if (position + size < span.Length)
                {
                    trailing = data.Slice(position + size, span.Length - position - size);
                }

                return true;
            }

            if (position + size >= span.Length)
            {
                return true;
            }

            position += size;
        }

        // One to three bytes after a block that is not the last cannot hold a block header: the parser reports them as a block it cannot read.
        headers.Add(data.Slice(position, span.Length - position));
        return true;
    }

    // The three headers of A_VORBIS (draft-ietf-cellar-codec, section 3.4.41): the number of packets minus one, the Xiph-laced lengths of
    // all but the last, then the packets.
    private static bool TryUnlaceVorbisHeaders(MappedBytes data, List<MappedBytes> headers, out string? why)
    {
        why = null;
        ReadOnlySpan<byte> span = data.Span;
        if (span.Length < 1 || span[0] != 2)
        {
            why = span.Length < 1 ? "is empty" : $"counts {Counts.Of(span[0] + 1, "packet", "packets")}";
            return false;
        }

        int position = 1;
        var sizes = new int[2];
        for (int i = 0; i < 2; i++)
        {
            long size = 0;
            while (true)
            {
                if (position >= span.Length)
                {
                    why = "ends inside the packet lengths";
                    return false;
                }

                byte value = span[position++];
                size += value;
                if (value != 255)
                {
                    break;
                }
            }

            if (size > span.Length)
            {
                why = "names packets larger than itself";
                return false;
            }

            sizes[i] = (int)size;
        }

        if (position + sizes[0] + sizes[1] > span.Length)
        {
            why = "names packets larger than itself";
            return false;
        }

        headers.Add(data.Slice(position, sizes[0]));
        headers.Add(data.Slice(position + sizes[0], sizes[1]));
        headers.Add(data.Slice(position + sizes[0] + sizes[1]));
        return true;
    }

    // The frames of a track in file order, each as the bytes it came from (with the track's content encoding undone), after the headers
    // that come from the CodecPrivate.
    private IEnumerable<MappedBytes> Packets(SegmentState segment, TrackInfo track, List<int>? indexes, List<MappedBytes> headers, Decoder? decoder)
    {
        // Where the CodecPrivate fails a CRC-32 (the Tracks or an element above it), what the codec decodes with is in doubt, so every packet counts as failing.
        // Native PCM has no CodecPrivate: its Audio element says how the samples are laid out, and no check of the frames would show a wrong depth or channel count (TTA
        // takes its figures from there too, but its frames have checksums).
        long setup = track.CodecPrivateOffset;
        if (track.CodecId?.StartsWith("A_PCM", StringComparison.Ordinal) == true)
        {
            // The last byte: a CRC-32 inside the Audio element covers what follows it there, not the element's start.
            Node audio = track.AudioNode ?? track.Node;
            setup = audio.Offset + audio.Length - 1;
        }

        bool failsSetup = setup >= 0 && _failedCrc.Exists(r => setup >= r.Start && setup < r.End);
        foreach (MappedBytes header in headers)
        {
            yield return failsSetup ? header.AsChecksumFailed() : header;
        }

        Records records = segment.Records;
        ulong number = track.Number ?? 0;
        bool marksKeyframes = segment.Statistics.TryGetValue(number, out TrackStatistics? statistics) && statistics.HasNonKeyframes;
        if (indexes is null)
        {
            yield break;
        }

        for (int n = 0; n < indexes.Count; n++)
        {
            if (n % 4096 == 0)
            {
                _context.CancellationToken.ThrowIfCancellationRequested();
            }

            BlockRecord block = records.Blocks[indexes[n]];
            if (block.Status is not (BlockStatus.None or BlockStatus.LaceSingle))
            {
                continue;
            }

            long position = block.FramesOffset;
            for (int f = 0; f < block.Frames; f++)
            {
                long declared = records.FrameSize(block, f);

                // A frame of a cut block that starts past the bytes present has none and is not handed over; the one the file ends inside is
                // cut (the last frame of a lace that states its sizes, whose last size is the rest of the block, or of a single frame).
                long present = Math.Min(declared, block.End - position);
                if (present <= 0 && declared > 0)
                {
                    break;
                }

                int size = (int)present;
                byte[] data = ReadAt(position, size);
                MappedBytes packet;
                bool isCut = block.IsCut && (present < declared || (block.Lacing != Lacing.FixedSize && f == block.Frames - 1));
                try
                {
                    packet = decoder is null ? new MappedBytes(data, position) { FailsChecksum = block.FailsChecksum } : decoder.Decode(data, position, this);
                    if (block.FailsChecksum || failsSetup)
                    {
                        packet = packet.AsChecksumFailed();
                    }

                    // A BlockGroup without ReferenceBlock says that its Block needs no other one, which of a lace holds for the first frame only: a later one may need an earlier one.
                    if (marksKeyframes && (f == 0 || !block.IsInGroup))
                    {
                        packet = packet.AsSyncSample(block.IsRandomAccessPoint);
                    }
                }
                catch (InvalidDataException ex)
                {
                    _findings.AddNow(Severity.Warning, "matroska.frame-encoding-invalid",
                        $"A frame of Track {number} at 0x{position:X} cannot be read back from the track's ContentEncodings (RFC 9559, section 5.1.4.1.31): {ex.Message} The frames from there on are not analyzed.", track.Node);
                    yield break;
                }

                yield return isCut ? packet.AsCut() : packet;
                position += size;
            }
        }
    }

    // The length of a track whose frames are encrypted, as the clear track's codec parser would count it. Only Opus drops a delay from its samples: its
    // pre-skip (the OpusHead's when the CodecPrivate is readable, else the CodecDelay, RFC 9559 section 5.1.4.1.25); the other codec parsers ignore the CodecDelay.
    private static double EncryptedDuration(SegmentState segment, TrackInfo track, MappedBytes? privateData)
    {
        double delay = 0;
        if (Codecs.RouteOf(track.CodecId ?? string.Empty) == "opus")
        {
            ReadOnlySpan<byte> head = privateData is null ? default : privateData.Span;
            delay = head.Length >= 12 && head[..8].SequenceEqual("OpusHead"u8) ? System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(head[10..]) / 48000.0
                : track.CodecDelayNode is null ? 0 : track.CodecDelay / 1e9;
        }

        return Math.Max(0, ContainerDuration(segment, track) - delay);
    }

    // The DiscardPadding of the track's last block in seconds, 0 where the track has none, a negative one (padding at the start of a block) or it is on
    // another block: RFC 9559 (section 5.1.3.5.7) gives it per block, and only the last block's ends the audio.
    private static double DiscardOf(SegmentState segment, TrackInfo track)
    {
        if (track.Number is not { } number || !segment.DiscardPaddings.TryGetValue((uint)number, out (long Padding, int Block) found) || found.Padding <= 0)
        {
            return 0;
        }

        List<int>? blocks = segment.BlocksByTrack?.GetValueOrDefault(number);
        return blocks is { Count: > 0 } && blocks[^1] == found.Block ? found.Padding / 1e9 : 0;
    }

    // The length of a track in seconds from the timestamps of its blocks: the span between the first and the last, and the last block's frames at
    // the average step of a frame (the span over the frames of the blocks before the last, as a laced block holds several frames).
    private static double ContainerDuration(SegmentState segment, TrackInfo track)
    {
        TrackStatistics statistics = track.Statistics;
        double scale = segment.TimestampScale / 1e9;
        double span = statistics.Blocks > 0 && statistics.HasTimes ? (statistics.Largest - statistics.Smallest) * scale : 0;
        long last = Math.Max(1, statistics.LargestFrames);
        long before = statistics.Frames - statistics.LargestFrames;
        double step = statistics.Blocks > 1 && before > 0 ? span / before : (track.DefaultDuration is { } d ? d / 1e9 : 0);
        return statistics.HasTimes ? span + (step * last) : 0;
    }

    // What the container knows of a stream the codec parser did not report: the TrackEntry's audio settings and the totals of the blocks.
    private void AddContainerStream(SegmentState segment, TrackInfo track, Node? frames, StreamProtection? protection, MappedBytes? privateData = null, bool isUnordered = false)
    {
        TrackStatistics statistics = track.Statistics;
        string codecId = track.CodecId ?? string.Empty;
        // The samples of a track whose frames are not read come from the container's timing less the codec's delay, as the clear track's codec
        // parser counts them: for encrypted frames, and for encodings that cannot be ordered, encrypted or not, whose CodecPrivate is not trusted, so
        // that Opus takes the CodecDelay and not the OpusHead's pre-skip.
        bool areFramesEncrypted = protection is { IsEncrypted: true };
        bool areSamplesTimed = areFramesEncrypted || isUnordered;
        double duration = areSamplesTimed ? EncryptedDuration(segment, track, isUnordered ? null : privateData) : ContainerDuration(segment, track);
        // A sampling frequency that is not above 0 (matroska.audio-fields) is no rate: the stream has 0, not a guess.
        double rate = track.OutputSamplingFrequency is { } output && Codecs.IsRate(output) ? output
            : track.SamplingFrequency is { } stated ? (Codecs.IsRate(stated) ? stated : 0)
            : track.HasAudio ? 8000 : 0;
        int channels = track.HasAudio ? (int)Math.Min(track.Channels ?? 1, int.MaxValue) : 0;
        Node streamNode = frames ?? track.Node;
        streamNode.Kind = NodeKind.Stream;
        Node? writer = ResolveWriter(segment, streamNode, (track.AcmRoute ?? Codecs.RouteOf(codecId)) is { } route ? Codecs.WriterKind(codecId, track.AcmRoute) ?? route : codecId, NameOf(track) ?? codecId);
        (string? writerName, Confidence? writerConfidence) = ClaimRoles.Resolved(writer);
        _context.AddStream(new StreamInfo
        {
            Protection = protection,
            Nodes = [streamNode],
            Codec = NameOf(track) ?? (codecId.Length == 0 ? CodecNames.Other : codecId),
            SampleRate = (int)Math.Min(rate, int.MaxValue),
            Channels = channels,
            BitsPerSample = track.BitDepth is { } depth && codecId.StartsWith("A_PCM", StringComparison.Ordinal) ? (int)depth : null,
            Duration = duration,
            Samples = areSamplesTimed ? (long)Math.Round(duration * rate) : 0,
            AverageBitrate = ContainerDuration(segment, track) is > 0 and var length ? statistics.Bytes * 8 / length / 1000 : null,
            Writer = writerName,
            WriterConfidence = writerConfidence,
        });
    }

    // The writer of a stream the codec parser names none for, from the claims of the file (its tags) and of the Segment, the tags' first as the
    // router hands them to the codec parsers. Software known to write another kind of stream is a finding, as in the codec parsers. The
    // Writer node is made once for the Segment, in its Info element, which holds the claims' elements: the evidence points at them; a
    // Segment without an Info has the node under the stream's. A finding is reported once for the Segment, however many streams it holds.
    private Node? ResolveWriter(SegmentState segment, Node stream, string kind, string label)
    {
        // The Segment's own conflict is reported once, in PrepareWriterClaims; the library MuxingApp joins as evidence.
        List<EncoderClaim> claims = [.. _context.EncoderClaims, .. segment.OwnClaims.Where(c => segment.StreamClaims.Contains(c) || IsMuxingLibrary(segment, c.Text))];
        Node place = segment.InfoNode ?? stream;
        void Report(string code, string text, Node node)
        {
            if (segment.Reported.Add($"{code}|{node.Offset}|{text}"))
            {
                _findings.AddNow(Severity.Info, code, text, node);
            }
        }

        Node? writer = WriterDetection.Detect(claims,
            (name, value, description) => new Node(name, place.Offset, place.Length, value) { Description = description, Topic = ClaimRoles.TopicOf(name) },
            (claim, text, name) => Report("matroska.writer-claim-differs", WriterDetection.Disagreement(claim, text, name), claim.Source),
            isEvidenceAtSource: claims.All(c => c.Source.Offset >= place.Offset && c.Source.End <= place.End),
            familyOf: text => FamilyIn(segment, text),
            format: new WriterDetection.StreamFormat(kind, label, (claim, message, node) => Report("matroska.writer-other-format", message, node)));
        if (writer is null)
        {
            return null;
        }

        if (segment.InfoNode is null)
        {
            stream.Add(writer);
        }
        else if (segment.WriterNode is null)
        {
            segment.WriterNode = segment.InfoNode.Add(writer);
        }

        return writer;
    }

    private static int RoundedRate(double? rate) => rate is { } value && Codecs.IsRate(value) ? (int)Math.Min(Math.Round(value), int.MaxValue) : 0;

    // The codec's stream against the TrackEntry's Audio element: the sample rate and the number of channels must agree where the
    // codec states them (draft-ietf-cellar-codec, section 3.4).
    private void CompareStreams(TrackInfo track, string label, string codec, List<StreamInfo> streams)
    {
        var groups = new HashSet<int>();
        foreach (StreamInfo stream in streams)
        {
            if (!track.HasAudio)
            {
                return;
            }

            // The element states the track's main stream: the first of those that play together, not the ones beside it (multilingual channels, E-AC-3's further programs).
            if (stream.PlaybackGroup is { } group && !groups.Add(group))
            {
                continue;
            }

            bool rateKnown = track.SamplingFrequency is { } known && Codecs.IsRate(known) || track.OutputSamplingFrequency is { } knownOutput && Codecs.IsRate(knownOutput);
            bool rateMatches = stream.SampleRate == 0 || codec == "opus" || !rateKnown
                || stream.SampleRate == RoundedRate(track.SamplingFrequency) || stream.SampleRate == RoundedRate(track.OutputSamplingFrequency)
                // The core's rate, where no other output rate is stated beside it.
                || (stream.CoreSampleRate != 0 && stream.CoreSampleRate == RoundedRate(track.SamplingFrequency)
                    && (track.OutputSamplingFrequency is null || RoundedRate(track.OutputSamplingFrequency) == stream.CoreSampleRate));
            if (!rateMatches)
            {
                string stated = track.SamplingFrequency is { } rate ? Values.Frequency(rate) : "none";
                _findings.AddNow(Severity.Warning, "matroska.sample-rate-differs",
                    $"{label} states a sampling frequency of {stated} Hz{(track.OutputSamplingFrequency is { } output ? $" and an output sampling frequency of {Values.Frequency(output)} Hz" : string.Empty)}, but its {stream.Codec} frames are coded at {Counts.Number(stream.SampleRate)} Hz.",
                    track.SamplingFrequencyNode ?? track.AudioNode ?? track.Node);
            }

            ulong stated2 = track.Channels ?? 1;
            bool parametric = codec == "aac" && (stated2 == 1 || stream.Channels == 1) && (stated2 == 2 || stream.Channels == 2);
            if (stream.Channels != 0 && (ulong)stream.Channels != stated2 && (ulong)stream.CoreChannels != stated2 && !parametric)
            {
                _findings.AddNow(Severity.Warning, "matroska.channels-differ",
                    $"{label} states {Counts.Number(stated2)} {(stated2 == 1 ? "channel" : "channels")}, but its {stream.Codec} frames hold {Counts.Number(stream.Channels)}.", track.ChannelsNode ?? track.AudioNode ?? track.Node);
            }
        }
    }

    // What the track's ContentEncodings (RFC 9559 section 5.1.4.1.31) make of its frames and of its CodecPrivate, worked out once for the finding and
    // the stream's protection. The encodings apply from the highest ContentEncodingOrder down, each to the parts its ContentEncodingScope names
    // (bit 1 the frames, bit 2 the CodecPrivate). Header stripping and zlib are undone; encryption, the other compressions and other encoding
    // types are not, and the part they cover is blocked.
    //
    // Bit 4 (the next encoding, which players do not support) of any encoding makes the settings of the next one unreadable: its algorithm, its
    // compression settings and its claim to be "not encrypted" cannot be trusted. That encoding is not read; the parts it applies to count as
    // encrypted by the hiding encryption, which the scheme names (the outermost of a chain). Under a hiding that does not encrypt, a hidden
    // encryption, or any encoding after an encryption hidden in the chain, counts as encrypted by an unknown algorithm and a hidden compression
    // as not read. An encryption covers a part of the track only through its scope: one that names neither the frames nor the CodecPrivate
    // covers nothing, hidden or not, and the scheme is named only from encodings that cover something.
    private EncodingPlan PlanOf(TrackInfo track)
    {
        var plan = new EncodingPlan();

        // Encodings that cannot be ordered are not trusted: neither the frames nor the CodecPrivate are read, and the track is encrypted unless shown
        // otherwise, as MP4's rule is, when any of them is an encryption (type 1; a ContentEncryption under another type must be ignored, section 5.1.4.1.31.8).
        if (track.HasDuplicateOrders)
        {
            plan.IsAmbiguous = true;
            plan.Protection = track.Encodings.Any(e => e.Type == 1)
                ? new StreamProtection { Scheme = "Matroska ContentEncryption", IsEncrypted = true }
                : null;
            return plan;
        }

        Cover? first = null;
        bool isFramesEncrypted = false;

        // The CodecPrivate is covered only if the track has one.
        bool hasPrivate = track.CodecPrivateOffset >= 0 && track.CodecPrivateLength > 0;
        foreach (OrderedEncoding ordered in track.OrderedEncodings())
        {
            EncodingInfo encoding = ordered.Encoding;
            Step? step = null;
            string? problem = null;
            bool isEncryption = false;
            Cover? cover = null;
            if (ordered.Hider is not null)
            {
                isEncryption = ordered.IsHiddenEncrypted;
                if (isEncryption)
                {
                    // An encryption hidden in the chain may be the one that encrypts it, with an algorithm nobody can read: the scheme then has no algorithm.
                    cover = new Cover(ordered.HiderEncrypts && !ordered.HasHiddenEncryption ? EncryptionName(ordered.Hider!) : null);
                    problem = cover.Name is { } hiddenName ? $"encrypted ({hiddenName})" : "encrypted";
                }
                else
                {
                    problem = "coded with settings that another encoding hides, which the analyzer does not undo";
                }
            }

            // ContentEncryption is ignored unless the type is 1 (section 5.1.4.1.31.8); ContentEncAlgo 0 states that the data are not
            // encrypted (Table 24), so such an encoding changes nothing.
            else if (encoding.Type == 1)
            {
                if (encoding.HasEncryption && encoding.EncryptionAlgorithm == 0)
                {
                    continue;
                }

                isEncryption = true;
                cover = new Cover(EncryptionName(encoding));
                problem = cover.Name is { } name ? $"encrypted ({name})" : "encrypted";
            }
            else if (encoding.Type != 0)
            {
                problem = $"coded with the ContentEncodingType {encoding.Type}, which the analyzer does not undo";
            }
            else
            {
                step = encoding.CompressionAlgorithm switch
                {
                    3 => encoding.SettingsLength is >= 0 and <= 1 << 16 ? new Step(true, encoding.SettingsOffset >= 0 ? ReadAt(encoding.SettingsOffset, (int)encoding.SettingsLength) : [], encoding.SettingsOffset) : null,
                    0 => new Step(false, [], -1),
                    _ => null,
                };
                if (step is null)
                {
                    problem = $"compressed with {Values.Named("ContentCompAlgo", encoding.CompressionAlgorithm) ?? $"algorithm {encoding.CompressionAlgorithm}"}, which the analyzer does not undo";
                }
            }

            plan.Frames.Apply(encoding.AppliesToFrames, isEncryption, problem, step);
            plan.Private.Apply(encoding.AppliesToCodecPrivate && hasPrivate, isEncryption, problem, step);

            // An encryption covers a part of the track only through its own scope (an encryption with bit 4 covers what the encoding it hides covers).
            if (!encoding.AppliesToFrames && !(encoding.AppliesToCodecPrivate && hasPrivate))
            {
                continue;
            }

            if (cover is not null)
            {
                first ??= cover;
                if (encoding.AppliesToFrames)
                {
                    isFramesEncrypted = true;
                }
            }
        }

        // The scheme is that of the first encryption, from the highest order down, that covers a part of the track; the samples are encrypted when the
        // frames are, and in the clear when only the CodecPrivate is.
        if (first is not null)
        {
            plan.Protection = new StreamProtection
            {
                Scheme = first.Name is { } name ? $"Matroska ContentEncryption, {name}" : "Matroska ContentEncryption",
                IsEncrypted = isFramesEncrypted,
            };
        }

        return plan;
    }

    // The encryption that covers a part of the track, by the name of its algorithm; null where the algorithm is unknown.
    private sealed record Cover(string? Name);

    // The algorithm of a ContentEncryption element and, for AES (ContentEncAlgo 5), its cipher mode; AESSettingsCipherMode is not set for another
    // algorithm (Table 27). Null where the encoding has no ContentEncryption element.
    private static string? EncryptionName(EncodingInfo encoding)
    {
        if (!encoding.HasEncryption)
        {
            return null;
        }

        if (encoding.EncryptionAlgorithm == 5 && encoding.CipherMode is { } mode)
        {
            return Values.Named("AESSettingsCipherMode", mode) ?? $"AES, mode {mode}";
        }

        return Values.Named("ContentEncAlgo", encoding.EncryptionAlgorithm) ?? $"algorithm {encoding.EncryptionAlgorithm}";
    }

    // What one part of a track (its frames or its CodecPrivate) goes through.
    private sealed class Pipeline(int limit)
    {
        private readonly List<string> _problems = [];

        public List<Step> Steps { get; } = [];

        public bool IsEncrypted { get; private set; }

        // What the steps undo, for a finding: "zlib compression", "header stripping" or both.
        public string Kinds => Steps.Any(x => !x.IsStripping) ? (Steps.Any(x => x.IsStripping) ? "zlib compression and header stripping" : "zlib compression") : "header stripping";

        // One header stripping and nothing else: the frames map to the file, the stripped bytes to the one ContentCompSettings they come from.
        public bool IsStrippingOnly => Steps.Count == 1 && Steps[0].IsStripping;

        public Decoder? Decoder => Steps.Count == 0 || _problems.Count > 0 ? null : new Decoder(Steps, limit);

        public void Apply(bool applies, bool isEncryption, string? problem, Step? step)
        {
            if (!applies)
            {
                return;
            }

            IsEncrypted |= isEncryption;
            if (problem is not null)
            {
                if (!_problems.Contains(problem))
                {
                    _problems.Add(problem);
                }
            }
            else if (_problems.Count == 0 && step is not null)
            {
                if (Steps.Count < MaxEncodingSteps)
                {
                    Steps.Add(step);
                }
                else
                {
                    _problems.Add($"coded with more than {MaxEncodingSteps} ContentEncodings, which the analyzer does not undo");
                }
            }
        }

        // What keeps the part from being read, the encryption first; null where it can be read.
        public string? Describe() =>
            _problems.Count == 0 ? null : "is " + string.Join(" and ", _problems.OrderBy(p => p.StartsWith("encrypted", StringComparison.Ordinal) ? 0 : 1));
    }

    private sealed class EncodingPlan
    {
        // Two encodings share a ContentEncodingOrder: nothing of the track is read.
        public bool IsAmbiguous { get; set; }

        public Pipeline Frames { get; } = new(MaxInflated);

        public Pipeline Private { get; } = new(MaxCodecPrivate);

        // Set where an encryption (not ContentEncAlgo 0) is declared: IsEncrypted only when it covers the frames. ContentEncKeyID names a key and no DRM system.
        public StreamProtection? Protection { get; set; }
    }

    // Offset: where the ContentCompSettings bytes of a header stripping are in the file (-1 where it has none), which is where the stripped bytes come from.
    private sealed record Step(bool IsStripping, byte[] Prefix, long Offset);

    // Undoes the steps in order: stripped bytes are put back in front of the data, zlib data is inflated. Where one stripping is all there is and the codec parser takes frames so, the
    // result maps to the file: the stripped bytes to the ContentCompSettings they come from, then the frame's own (the ranges are in file order, which a Tracks element after the
    // Clusters breaks: that frame is opaque, as an inflated one is).
    private sealed class Decoder(List<Step> steps, int limit, bool mapsToFile = false)
    {
        // The decoder that maps the frames it puts bytes back in front of to the file (the codec parsers that place their nodes in the bytes a frame is made of take them so).
        public Decoder WithMapping(bool mapsToFile) => new(steps, limit, mapsToFile);

        public MappedBytes Decode(byte[] data, long offset, FileReader owner)
        {
            byte[] current = data;
            foreach (Step step in steps)
            {
                current = step.IsStripping ? [.. step.Prefix, .. current] : Inflate(current, limit);
            }

            if (mapsToFile && steps.All(s => s.IsStripping))
            {
                var ranges = new List<ByteRange>();
                for (int i = steps.Count - 1; i >= 0; i--)
                {
                    if (steps[i].Offset >= 0 && steps[i].Prefix.Length > 0)
                    {
                        ranges.Add(new ByteRange(steps[i].Offset, steps[i].Prefix.Length));
                    }
                }

                ranges.Add(new ByteRange(offset, data.Length));
                long previousEnd = -1;
                bool isOrdered = true;
                foreach (ByteRange range in ranges.Where(r => r.Length > 0))
                {
                    isOrdered &= range.Offset >= previousEnd;
                    previousEnd = range.End;
                }

                if (isOrdered)
                {
                    return new MappedBytes(current, ranges);
                }
            }

            return MappedBytes.Opaque(current, offset, offset + data.Length);
        }

        private static byte[] Inflate(byte[] data, int limit)
        {
            bool isTooLarge = false;
            try
            {
                using var input = new MemoryStream(data);
                using var zlib = new ZLibStream(input, CompressionMode.Decompress);
                using var output = new MemoryStream();
                var buffer = new byte[8192];
                int read;
                while ((read = zlib.Read(buffer, 0, buffer.Length)) > 0)
                {
                    output.Write(buffer, 0, read);
                    if (output.Length > limit)
                    {
                        isTooLarge = true;
                        break;
                    }
                }

                if (!isTooLarge)
                {
                    return output.ToArray();
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException)
            {
                throw new InvalidDataException("The zlib-compressed data is damaged or cut short (RFC 1950).");
            }

            throw new InvalidDataException("The zlib-compressed data inflates to more than the analyzer reads.");
        }
    }
}
