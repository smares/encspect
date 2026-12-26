namespace Encspect.Formats.MpegAudio.Mp3Hd;

// What the parser stores in the buffers a mp3HD session lends, for each channel: per granule the lines of the MP3 frame as integers (after joint stereo, short
// blocks in the order of their windows), the residual after the lossless stereo step, the block type and the number of coded lines.
internal static class Mp3HdLentLayout
{
    public const int Lines = Mp3HdResidual.Lines;
    public const int Residual = Lines;
    public const int BlockType = 2 * Lines;
    public const int Count = BlockType + 1;
    public const int GranuleStride = Count + 1;

    // In the first channel's buffer: whether the unit is written from the MP3 frame alone.
    public const int IsCoreAlone = 2 * GranuleStride;
    public const int PerChannel = IsCoreAlone + 1;
}
