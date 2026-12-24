using Encspect.Core;
using Encspect.Formats.MpegAudio.Extension;

namespace Encspect.Formats.MpegAudio;

// An extension bitstream opened alone (ISO/IEC 13818-3 2.5): the frames are listed and checked, but nothing in the file states a rate, layer or
// channels, so its stream is no audio stream. The base stream is not looked for, as a correction file does not look for its file.
public sealed class MpegExtensionParser : IFormatParser
{
    // The classes (docs/architecture.md, "Classes"): a chain whose CRCs hold as MPEG audio's chain is; a chain of sync words and lengths whose CRCs
    // fail, as some files state none that holds, below that.
    private const int VerifiedClass = 90;
    private const int UnverifiedClass = 60;

    // The frames a chain needs where their CRCs hold (fewer where they end with the data), and where they fail.
    private const int VerifiedFrames = 3;
    private const int UnverifiedFrames = 8;

    public string Name => "MPEG-2 extension bitstream";

    public SniffResult Sniff(SniffContext context)
    {
        var blocks = new BlockReader(context.Reader);
        long start = context.Reader.Start;
        long position = start;
        int frames = 0;
        int verified = 0;
        while (frames < SniffResult.MaxFrames && ExtensionChain.TryReadFrame(blocks, position, context.Reader.End, out ExtensionEntry frame))
        {
            if (frame.IsTruncated)
            {
                break;
            }

            frames++;
            verified += frame.IsCrcValid ? 1 : 0;
            position = frame.End;
        }

        if (frames > 0 && verified == frames && (frames >= VerifiedFrames || position == context.Reader.End))
        {
            return new SniffResult(VerifiedClass, start, frames, verified, End: position);
        }

        return frames >= UnverifiedFrames ? new SniffResult(UnverifiedClass, start, frames, verified, "CRCs fail", position) : SniffResult.None;
    }

    public void Parse(ParseContext context)
    {
        var blocks = new BlockReader(context.Reader);
        ExtensionChain chain = ExtensionChain.Read(blocks, context.Reader.Start, context.Reader.End, context.CancellationToken);
        ExtensionNodes.Add(context, chain, null, isAlone: true);
    }
}
