using Encspect.Core;

namespace Encspect.Formats.Wma;

// The parser's side of the decoding of one stream of Windows Media Audio Voice (docs/design/lossy-decoders.md, "The parser and decoder split"): the walk of VoiceStream stores each
// superframe's values in the writer, and this copies them into the buffers the session lends and hands the superframe over at its position at the coded stage (the sum of the samples
// of the superframes before it, those counted as lost included). A superframe that fails is handed over unreadable. A reading that drops superframes the walk does not count (the rest
// of a media object after a failure, a start with no spillover) is a gap the next superframe is told of, and the superframes counted as lost before it are in its record, so that the
// decoder's frame counter, which selects the comfort noise, advances as it would have (docs/design/wma-voice-decoding.md, "What crosses a lost superframe").
internal sealed class VoiceDecodeFeed
{
    internal const string CodecId = "wma-voice";

    private static readonly byte[] Zeros = new byte[VoiceParameters.CacheBytes + 16];

    private readonly Node _stream;
    private readonly IDecodeSession _session;
    private readonly VoiceRecordWriter _writer = new();
    private int _lost;
    private bool _isGap;

    public VoiceDecodeFeed(AnalysisContext context, Node stream, VoiceParameters parameters)
    {
        _stream = stream;
        _session = context.StartDecoding(CodecId, new DecodeSetup
        {
            Stream = stream,
            Channels = 1,
            BitsPerSample = 32,
            IsLossy = true,
            Shared = parameters,
        });
    }

    // In the record's count of lost superframes: set on a superframe that audio the file no longer holds would have read with.
    internal const int IsBeforeLossBit = 1 << 29;

    public bool IsDecoding => _session.IsDecoding;

    // Set before the walk reads the superframe still cached after the last packet of a file that ends early: in the whole file the next packet's header gives its flag for
    // residual LSPs, so what is read from the cache alone may be another superframe (docs/formats/asf-wma.md, "A file that ends early").
    public bool IsBeforeLoss { get; set; }

    // The values of the superframe being read, or null where nothing is decoded.
    public VoiceRecordWriter? Writer => _session.IsDecoding ? _writer : null;

    // A superframe the walk read whole, whose values the writer holds. bytes: how many bytes of the file it took.
    public void Superframe(long first, int samples, bool failsChecksum, int bytes = 1)
    {
        if (!_session.IsDecoding)
        {
            return;
        }

        ReadOnlySpan<int> values = _writer.Values;
        SampleBuffers lent = _session.Lend(values.Length + 1, 1);
        if (!lent.IsEmpty)
        {
            lent.Narrow[0] = _lost | (IsBeforeLoss ? IsBeforeLossBit : 0);
            values.CopyTo(lent.Narrow[1..]);
        }

        bool follows = _isGap;
        _lost = 0;
        _isGap = false;
        _session.Decode(new CodedFrame(new MappedBytes(Zeros.AsMemory(0, Math.Clamp(bytes, 1, Zeros.Length)), _stream.Offset), "Superframe", first, samples)
        {
            IsWalked = !lent.IsEmpty,
            FailsChecksum = failsChecksum,
            FollowsGap = follows,
            Node = _stream,
        });
    }

    // A superframe the walk counts as lost: it declares samples and outputs none.
    public void Lost(long first, int samples)
    {
        _lost++;
        if (_session.IsDecoding)
        {
            _session.Decode(new CodedFrame(new MappedBytes(ReadOnlyMemory<byte>.Empty, _stream.Offset), "Superframe", first, samples) { IsUnreadable = true, Node = _stream });
        }
    }

    // Superframes the walk does not count were dropped before the next one.
    public void Gap() => _isGap = true;

    public StreamVerification Finish() => _session.Finish([]);
}
