namespace Encspect.Core;

// What the context of every parser that reports data offers: findings, streams, what tags say about
// the encoder, cancellation, and the routes through which a container hands bytes to the codec and
// tag parsers that know them. Parsers never reference each other; they reach other parsers only
// through these routes, which the host serves.
public abstract class AnalysisContext
{
    private readonly List<Finding> _findings = [];
    private readonly List<StreamInfo> _streams = [];
    private readonly List<EncoderClaim> _encoderClaims;
    private readonly List<GaplessClaim> _gaplessClaims;
    private readonly StatedLevelList _statedLevels = new();
    private readonly TagFieldList _tagFields = new(TagFieldList.MaxPerContext);
    private int _statedOmitted;
    private readonly IParserRouter? _router;
    private readonly AnalysisContext? _decodingOwner;

    // decodingOwner: the context whose decoding sessions the sessions of this one are, where a parser runs another over a payload of its own (MPEG audio in a container):
    // the sessions then belong to the owner, which the host ends them through, and they route as the owner's do.
    private protected AnalysisContext(CancellationToken cancellationToken, IReadOnlyList<EncoderClaim>? encoderClaims, IParserRouter? router, AnalysisContext? decodingOwner = null,
        IReadOnlyList<GaplessClaim>? gaplessClaims = null)
    {
        _gaplessClaims = [.. gaplessClaims ?? []];
        CancellationToken = cancellationToken;
        _encoderClaims = [.. encoderClaims ?? []];
        _router = router ?? decodingOwner?._router;
        _decodingOwner = decodingOwner;
    }

    private protected IParserRouter? Router => _router;

    // Reads check it already; loops that only compute, over every frame or packet, check it every
    // few thousand iterations.
    public CancellationToken CancellationToken { get; }

    // What the file's tags say about the encoder, in file order, including tags parsed through
    // ParseTag so far. In a CodecContext it also holds, after the file's, the claims the container made
    // about that one stream (CodecConfiguration.Claims), which are not tags.
    public IReadOnlyList<EncoderClaim> EncoderClaims => _encoderClaims;

    // What the file's tags say about the samples to trim for gapless playback, in file order.
    public IReadOnlyList<GaplessClaim> GaplessClaims => _gaplessClaims;

    // What the tags parsed through ParseTag so far state about gain and loudness; they join the audio streams of this context.
    public IReadOnlyList<StatedLevel> StatedLevels => _statedLevels.Items;

    public int StatedLevelsOmitted => _statedLevels.Omitted + _statedOmitted;

    public void AddStatedLevel(StatedLevel level) => _statedLevels.Add(level);

    // Entries a tag's limit left out.
    public void OmitStatedLevels(int count) => _statedOmitted += count;

    // The fields of the tags parsed through ParseTag and of a container's own metadata, in the order they were added.
    public IReadOnlyList<TagField> TagFields => _tagFields.Items;

    public void AddTagField(TagField field) => _tagFields.Add(field);

    public void AddTagField(TagFieldKind kind, string? text, string carrier, Node source) => _tagFields.Add(kind, text, carrier, source);

    public IReadOnlyList<Finding> Findings => _findings;

    public IReadOnlyList<StreamInfo> Streams => _streams;

    // count: how many cases a finding reported once per stream stands for.
    public void AddFinding(Severity severity, string code, string message, Node? node = null, int count = 1)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        _findings.Add(new Finding(severity, code, message, node) { Count = count });
    }

    public void AddStream(StreamInfo stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        _streams.Add(stream);
    }

    // Replaces a stream this context holds, such as one a codec reported through a route, by a
    // completed copy: a container adds the channel layout it states where the codec states none.
    public void UpdateStream(StreamInfo stream, StreamInfo updated)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(updated);

        // A stream is usually updated right after it was added.
        int index = _streams.Count - 1;
        while (index >= 0 && !ReferenceEquals(_streams[index], stream))
        {
            index--;
        }

        if (index < 0)
        {
            throw new ArgumentException("The stream is not one of this context's.", nameof(stream));
        }

        _streams[index] = updated;
    }

    public void AddGaplessClaim(GaplessClaim claim)
    {
        ArgumentNullException.ThrowIfNull(claim);

        int index = _gaplessClaims.FindLastIndex(c => c.Source.Offset <= claim.Source.Offset);
        _gaplessClaims.Insert(index + 1, claim);
    }

    // Kept in file order, after claims from the same offset.
    public void AddEncoderClaim(EncoderClaim claim)
    {
        ArgumentNullException.ThrowIfNull(claim);

        int index = _encoderClaims.FindLastIndex(c => c.Source.Offset <= claim.Source.Offset);
        _encoderClaims.Insert(index + 1, claim);
    }

    // Hands one contiguous payload, such as a WAV data chunk of MPEG audio, to the codec parser
    // with that ID, which adds its nodes under parent; its findings and streams join this
    // context's. Returns false when no codec parser has the ID, and reports nothing then. Damage
    // and parser failures inside the payload become findings on parent, so the container carries
    // on; only cancellation passes through. configuration is what the container stores about the
    // coding elsewhere, such as AAC's AudioSpecificConfig, or null. claims are what the container states about the encoder or the writer of
    // this one stream (a Matroska Segment's apps), whether or not there is a configuration; CodecConfiguration.Claims are what the container read
    // about the coding itself (MP4's sample-entry layout). The codec parser weighs both after the file's, and they, like every claim the codec
    // parser makes, stay with the stream.
    public bool ParseStream(string codecId, Node parent, ByteReader payload, CodecConfiguration? configuration = null, IReadOnlyList<EncoderClaim>? claims = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(codecId);
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(payload);

        int before = _streams.Count;
        bool routed = _router?.ParseStream(this, codecId, parent, payload, configuration, claims) ?? false;
        MarkStreamStart(parent, before);
        return routed;
    }

    // Whether the codec parser with that ID recognizes the payload as a stream of its coding (ICodecParser.Recognizes), for a container
    // whose own fields do not say what its data holds, before it hands the data to ParseStream. False when no codec parser has the ID
    // or the payload is none of its coding; nothing is added to the report except a finding on parent if the codec parser fails.
    public bool Recognizes(string codecId, Node parent, ByteReader payload)
    {
        ArgumentException.ThrowIfNullOrEmpty(codecId);
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(payload);

        return _router?.Recognizes(this, codecId, parent, payload) ?? false;
    }

    // As ParseStream, for a codec whose data the container hands over as packets, such as Ogg
    // pages or MP4 samples. The packets are enumerated once, while the codec parser runs, so a
    // container may read them lazily; it reports damage in its own pages and ends the sequence
    // rather than throwing.
    public bool ParsePackets(string codecId, Node parent, IEnumerable<MappedBytes> packets, CodecConfiguration? configuration = null, IReadOnlyList<EncoderClaim>? claims = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(codecId);
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(packets);

        int before = _streams.Count;
        bool routed = _router?.ParsePackets(this, codecId, parent, packets, configuration, claims) ?? false;
        MarkStreamStart(parent, before);
        return routed;
    }

    // The first node of every stream is of Kind Stream: where a codec parser starts a stream it reports at the container's own node, that node becomes
    // one (a codec parser that makes a node of its own under parent has made it of that Kind already). The precondition is that parent is the start of
    // exactly one stream: a container that hands one node to the codec parsers of several streams (ASF's Data Object) gives each its own node, or undoes the mark.
    private void MarkStreamStart(Node parent, int before)
    {
        for (int i = before; i < _streams.Count; i++)
        {
            if (_streams[i].Nodes.Count > 0 && ReferenceEquals(_streams[i].Nodes[0], parent))
            {
                parent.Kind = NodeKind.Stream;
            }
        }
    }

    // Hands a tag that a container holds whole, such as the ID3v2 tag in a RIFF or AIFF chunk, to
    // the tag parser of that name (ITagParser.Name). The tag must start at the start of slice and
    // fit in it. An accepted tag is added under parent as the host shows top-level tags, with its
    // Detection; its findings and encoder claims join this context's. Returns the added node, or
    // null when no tag parser has the name (nothing is reported then) or no tag was accepted (a
    // finding on parent says why).
    public Node? ParseTag(string tagName, ByteReader slice, Node parent)
    {
        ArgumentException.ThrowIfNullOrEmpty(tagName);
        ArgumentNullException.ThrowIfNull(slice);
        ArgumentNullException.ThrowIfNull(parent);

        return _router?.ParseTag(this, tagName, slice, parent);
    }

    // As ParseTag, for a tag that a container or codec took apart, such as the Vorbis comment
    // packet of an Ogg stream, which may span pages: the tag starts at the first byte and its nodes
    // point at the file through the bytes' map (ITagParser.ParseWhole with mapped bytes).
    public Node? ParseTag(string tagName, MappedBytes tag, Node parent)
    {
        ArgumentException.ThrowIfNullOrEmpty(tagName);
        ArgumentNullException.ThrowIfNull(tag);
        ArgumentNullException.ThrowIfNull(parent);

        return _router?.ParseTag(this, tagName, tag, parent);
    }

    // Starts the decoding of one stream by the decoder with that codec ID. Never null: where decoding was not asked for,
    // or no decoder has the ID, or the decoder declares no checksum (IDecoder.DeclaresChecksums) and neither measurements nor
    // output were asked for, the session decodes nothing and its Finish says so. The parser hands the session each
    // frame it reads and ends it with Finish; a session it leaves open is ended when its route or the format parser
    // returns (docs/design/decoders.md, "Ending sessions").
    // A stream whose channels or sample width the decoder cannot take (below 1, or above 64 bits) is not decoded and the host reports
    // decode.not-possible, so a parser may pass what the file states; a null setup or stream is the parser's bug.
    public IDecodeSession StartDecoding(string codecId, DecodeSetup setup)
    {
        ArgumentException.ThrowIfNullOrEmpty(codecId);
        ArgumentNullException.ThrowIfNull(setup);

        return _router?.StartDecoding(_decodingOwner ?? this, codecId, setup) ?? new UnroutedSession(setup);
    }

    // The session of a context without a router (a parser run by itself): no decoder exists to decode anything.
    private sealed class UnroutedSession(DecodeSetup setup) : IDecodeSession
    {
        private StreamVerification? _verification;

        public bool IsDecoding => false;

        public SampleBuffers Lend(int samples, int channels, bool needsWide = false) => default;

        public bool Decode(in CodedFrame frame) => false;

        public void Trim(long firstPosition, long endPosition)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(firstPosition);
            ArgumentOutOfRangeException.ThrowIfLessThan(endPosition, firstPosition);
        }

        public void TrimInner(long firstPosition, long samples)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(firstPosition);
            ArgumentOutOfRangeException.ThrowIfNegative(samples);
        }

        public void LeaveOutMeasurements(string reason, WithholdReason withheldAs)
        {
        }

        public void NoteEndAtLoss()
        {
        }

        public StreamVerification Finish(IReadOnlyList<ChecksumTally> stored)
        {
            ArgumentNullException.ThrowIfNull(stored);

            return _verification ??= new StreamVerification { Decoding = DecodeStatus.NoDecoder, IsLossy = setup.IsLossy, Checksums = [.. stored] };
        }
    }
}
