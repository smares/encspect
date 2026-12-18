using Encspect.Core;

namespace Encspect.Formats.Wav;

// The hand-over of a PCM data chunk to the decoder "pcm" (docs/design/spectral-analysis.md, "WAV, Wave64 and AIFF: a PCM decoder"). A session is started only for
// samples PcmCoding can describe, so data that is not PCM, or whose layout the file states inconsistently, is reported as it was before.
internal static class PcmRoute
{
    // The coding of the first data chunk's samples, or null where there is none to describe: a coding that does not store samples as they are, a width that
    // the coding does not have (the findings wav.float-bits and wav.companded-bits say so), a block alignment that states a wider slot for each channel than the width, samples
    // spread over the pieces of a wavl list, or samples that hold another stream (IEC 61937 bursts, DTS).
    public static PcmCoding? CodingOf(State s, WaveFormat format)
    {
        if (s.Burst is not null || s.CarriedCodec is not null || s.Data is null || format.Channels < 1 || DataChunks.IsWideSlot(format) || !IsWavlReadable(s))
        {
            return null;
        }

        // The block alignment is not taken, unless it states a wider slot (above): a file whose alignment is another multiple of the sample width (wav.block-align-mismatch) is read by the channels and the
        // container size, the figures every other part of the fmt chunk's layout states.
        PcmCoding? coding = WaveFormatRoutes.PcmCodingOf(format.CodingTag, format.Channels, format.Bits, 0, format.SampleRate, s.IsBigEndian, DataChunks.StreamLayout(format), out _);
        return coding is { Encoding: PcmEncoding.ALaw or PcmEncoding.MuLaw } && s.SilentSamples > 0 ? null : coding;
    }

    // Whether the audio is one data chunk with no silence, or the pieces of one wavl list (data and slnt chunks) that are whole sample frames: only then do the pieces
    // join into the samples the stream counts.
    private static bool IsWavlReadable(State s)
    {
        if (s.WavlList is null)
        {
            return s.SilentSamples == 0;
        }

        long silent = 0;
        foreach (WavlPiece piece in s.WavlPieces)
        {
            if (!ReferenceEquals(piece.List, s.WavlList))
            {
                return false;
            }

            silent += piece.SilentFrames;
        }

        return silent == s.SilentSamples;
    }

    // Starts the session, feeds it the samples and finishes it with no checksum (PCM stores none); null where there is no coding.
    public static StreamVerification? Run(State s, WaveFormat format, DataChunk data)
    {
        if (CodingOf(s, format) is not { } coding)
        {
            return null;
        }

        long frameBytes = coding.FrameBytes(format.Channels);
        if (s.WavlList is not null)
        {
            return RunWavl(s, format, coding, data, frameBytes);
        }

        long frames = data.Available / frameBytes;
        IDecodeSession session = s.Context.StartDecoding(PcmCoding.CodecId, new DecodeSetup
        {
            Stream = data.Node,
            Channels = format.Channels,
            BitsPerSample = coding.OutputBits,
            Samples = frames,
            Pcm = coding,
        });
        if (session.IsDecoding)
        {
            PcmFeed.Run(session, s.Reader.Slice(data.Start, data.Available), data.Start, frames, frameBytes, data.Node);
        }

        return session.Finish([]);
    }

    // The pieces of a wavl list in file order: the bytes of each data chunk and the frames of silence of each slnt chunk, which a piece that is not whole sample frames
    // would make out of step, so the list is then not decoded (wav.partial-sample-frame on that piece says so).
    private static StreamVerification? RunWavl(State s, WaveFormat format, PcmCoding coding, DataChunk data, long frameBytes)
    {
        long total = 0;
        foreach (WavlPiece piece in s.WavlPieces)
        {
            if (piece.Length % frameBytes != 0)
            {
                return null;
            }

            total += (piece.Length / frameBytes) + piece.SilentFrames;
        }

        IDecodeSession session = s.Context.StartDecoding(PcmCoding.CodecId, new DecodeSetup
        {
            Stream = data.Node,
            Channels = format.Channels,
            BitsPerSample = coding.OutputBits,
            Samples = total,
            Pcm = coding,
        });
        if (session.IsDecoding)
        {
            byte fill = coding.Encoding == PcmEncoding.UnsignedInteger ? (byte)0x80 : (byte)0;
            long done = 0;
            foreach (WavlPiece piece in s.WavlPieces)
            {
                if (piece.SilentFrames > 0)
                {
                    PcmFeed.RunSilence(session, piece.SilentFrames, frameBytes, fill, data.Node, done);
                    done += piece.SilentFrames;
                }
                else
                {
                    long frames = piece.Length / frameBytes;
                    PcmFeed.Run(session, s.Reader.Slice(piece.Start, piece.Length), piece.Start, frames, frameBytes, data.Node, done);
                    done += frames;
                }
            }
        }

        return session.Finish([]);
    }
}
