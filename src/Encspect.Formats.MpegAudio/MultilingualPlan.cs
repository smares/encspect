namespace Encspect.Formats.MpegAudio;

// What the parser tells the decoder about the multilingual channels of a stream (ISO/IEC 13818-3 2.5.1.18), and the side information of the frame it just read, which the
// decoder is called for next, on the same thread (the sample codes lie in the lent buffers).
internal sealed class MultilingualPlan(int channels, bool isHalfRate)
{
    private MultilingualData? _offered;
    private long _offeredFirstSample;

    public int Channels { get; } = channels;

    public bool IsHalfRate { get; } = isHalfRate;

    public void Offer(long firstSample, MultilingualData data) => (_offered, _offeredFirstSample) = (data, firstSample);

    public MultilingualData? Take(long firstSample)
    {
        MultilingualData? data = _offeredFirstSample == firstSample ? _offered : null;
        _offered = null;
        return data;
    }
}
