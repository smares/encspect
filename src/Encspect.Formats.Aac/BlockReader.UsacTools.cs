using Encspect.Core;

namespace Encspect.Formats.Aac;

internal sealed partial class BlockReader
{
    private void UsacSbrData(ref AacBits bits, Node? n, UsacElementLayout layout, int elementIndex, int channels) =>
        throw new BlockError("aac.usac-tool-not-read", "holds SBR data, which is not read yet", null);

    private void UsacMps212Data(ref AacBits bits, Node? n, UsacElementLayout layout, int elementIndex) =>
        throw new BlockError("aac.usac-tool-not-read", "holds MPEG Surround data, which is not read yet", null);

    private void UsacLpdChannelStream(ref AacBits bits, Node? n, int channel) =>
        throw new BlockError("aac.usac-tool-not-read", "holds an LPD channel stream, which is not read yet", null);

    private void UsacAudioPreRoll(ref AacBits bits, Node? n, int length)
    {
    }
}
