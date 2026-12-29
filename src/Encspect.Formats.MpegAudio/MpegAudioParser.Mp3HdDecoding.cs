using System.Collections;
using Encspect.Core;
using Encspect.Formats.MpegAudio.Mp3Hd;

namespace Encspect.Formats.MpegAudio;

// The feeding of the mp3HD decoder, once the data are known to belong to the stream: the MP3 frames are walked again and the lossless frames read again, a unit
// being one MP3 frame with its lossless frame (docs/design/mp3hd.md, "Decoder").
public sealed partial class MpegAudioParser
{
    internal const string Mp3HdCodecId = "mp3hd";

    private static void DecodeMp3Hd(StreamState state)
    {
        if (state.Mp3Hd is not { } stream)
        {
            return;
        }

        state.Feed.FeedMp3Hd(state, stream);
    }

    private sealed partial class DecodeFeed
    {
        public void FeedMp3Hd(StreamState state, Mp3HdStream stream)
        {
            (Node? node, int start) = (Candidates.FirstOrDefault(c => c.Index == stream.FirstFrame).Node, stream.FirstFrame);
            List<int> audio = stream.Audio;
            MpegHeader header = state.Build.Frames[stream.HeadFrame].Parsed;
            int channels = header.IsMono ? 1 : 2;
            var first = new byte[4];
            Entry head = state.Build.Frames[stream.HeadFrame];
            state.Blocks.ReadInto(head.Offset, first);
            IDecodeSession session = state.Context!.StartDecoding(Mp3HdCodecId, new DecodeSetup
            {
                Stream = node ?? state.Context.Root,
                Channels = channels,
                BitsPerSample = 16,
                Configuration = new MappedBytes(first, state.Build.Map?.FileOf(head.Offset) ?? head.Offset),
            });
            Sessions[start] = session;
            if (!session.IsDecoding)
            {
                return;
            }

            Mp3HdData data = stream.Data;
            long from = Mp3HdDelay + data.StartOffset;
            long to = from + Mp3HdSamples(stream);
            session.Trim(from, to);

            var mp3 = new Mp3HdMp3Frames(state, audio, channels);
            long end = data.FrameDataStart + data.FrameDataLength;
            var reader = new Mp3HdFrameReader(new Mp3HdBitReader(stream.Payload, end, data.IsStuffed), channels, data.StereoModeWidth, end);
            var residuals = new int[2][] { new int[Mp3HdResidual.Lines], new int[Mp3HdResidual.Lines] };
            byte[] bytes = [];
            Span<byte> types = stackalloc byte[4];
            types.Clear();
            bool isPending = false;

            // The bytes for main data since the last gap: a frame that reaches further back takes bytes from before it, which may not be the ones it was coded with.
            long heldSinceGap = long.MaxValue / 2;
            long position = 0;
            int units = Math.Max(audio.Count, stream.Frames.Count + 1);
            BitArray isBeforeFailed = UncheckedBeforeFailed(stream.Frames);
            BitArray isBesideFailed = BesideFailed(state.Build.Frames, audio, stream.Frames);
            for (int u = 0; u < units; u++)
            {
                state.Context.CancellationToken.ThrowIfCancellationRequested();
                Mp3HdFrame? lossless = u >= 1 && u - 1 < stream.Frames.Count && !stream.Frames[u - 1].IsLost ? stream.Frames[u - 1] : null;
                Mp3HdFrameLines lines = mp3.Result;
                bool isThere = true;
                Entry entry = default;
                if (u < audio.Count && audio[u] < 0)
                {
                    lines.Clear();
                    isThere = false;
                }
                else if (u < audio.Count)
                {
                    entry = state.Build.Frames[audio[u]];
                    isThere = mp3.TryCompute(u);
                    heldSinceGap = audio[u] > 0 && state.Build.Frames[audio[u] - 1].IsGap ? 0 : heldSinceGap;
                }
                else if (!stream.IsWhole)
                {
                    // A cut stream: the lines here are not known, so nothing is written and the samples are lost.
                    lines.Clear();
                    isThere = false;
                }
                else
                {
                    lines.Clear();

                    // The block types of a frame past the MP3 data follow those two frames back.
                    for (int c = 0; c < channels; c++)
                    {
                        bool isAfterShort = types[c] is 1 or 2;
                        lines.BlockTypes[c] = isAfterShort ? 2 : 0;
                        lines.BlockTypes[2 + c] = isAfterShort ? 3 : 0;
                    }
                }

                // types holds the second granule's types of the frame two back, then of the one before.
                for (int c = 0; c < channels; c++)
                {
                    types[c] = types[2 + c];
                    types[2 + c] = (byte)lines.BlockTypes[2 + c];
                }

                // Only the stream's last frame may hold one granule. Where the data end after a first granule and MP3 frames follow, the unit is decoded whole, the
                // second granule without a residual, so that nothing after it moves.
                int granules = u == 0 || u < audio.Count - 1 ? 2 : lossless?.Granules ?? 2;
                int samples = u == 0 ? 0 : granules * Mp3HdResidual.Lines;
                long sample = position;
                position += samples;
                long file = u < audio.Count ? state.Build.Map?.FileOf(isThere ? entry.Offset : head.Offset) ?? (isThere ? entry.Offset : head.Offset) : stream.Payload.SpanOf(stream.Frames[u - 1].Position, stream.Frames[u - 1].Length).Offset;
                SampleBuffers lent = isThere ? session.Lend(Mp3HdLentLayout.PerChannel, channels) : default;
                if (!isThere || lent.IsEmpty)
                {
                    session.Decode(new CodedFrame(new MappedBytes(ReadOnlyMemory<byte>.Empty, file), "Frame", sample, samples) { IsUnreadable = true });
                    isPending = true;
                    continue;
                }

                bool hasResidual = lossless is not null;
                bool fails = false;
                for (int g = 0; g < granules; g++)
                {
                    bool isRead = lossless is { } frame && g < frame.Granules && reader.TryReadResidual(frame.Position, frame, g, residuals[0], residuals[1]);
                    hasResidual &= isRead;
                    fails |= lossless is { } checkedFrame && g < checkedFrame.Granules && (!isRead || checkedFrame.Granule(g).Check == Mp3HdCheck.Fails);
                    for (int c = 0; c < channels; c++)
                    {
                        Span<int> to0 = lent.Channel(c).Slice(g * Mp3HdLentLayout.GranuleStride, Mp3HdLentLayout.GranuleStride);
                        lines.Lines[(g * 2) + c].CopyTo(to0);
                        if (isRead)
                        {
                            residuals[c].CopyTo(to0[Mp3HdLentLayout.Residual..]);
                        }
                        else
                        {
                            to0.Slice(Mp3HdLentLayout.Residual, Mp3HdResidual.Lines).Clear();
                        }

                        to0[Mp3HdLentLayout.BlockType] = lines.BlockTypes[(g * 2) + c];
                        to0[Mp3HdLentLayout.Count] = lines.Counts[(g * 2) + c];
                    }
                }

                lent.Channel(0)[Mp3HdLentLayout.IsCoreAlone] = hasResidual ? 0 : 1;

                // Without its lossless frame the core is written alone, and left out of the measurements. A wrong MP3 line reaches the five granules after its own,
                // a residual only the next one.
                // A wrong CRC, damaged Huffman data, a change of the channel mode beside the frame (the encoder makes none), main data from before lost sync, and
                // lost sync or main data that overlap right after the frame say that the MP3 lines may be wrong. So may the number of a frame that the checks around it
                // do not prove, where the MP3 sizes do not fit or numbers changed. An intensity stereo position read from before missing frames shows in no check.
                bool isAcrossGap = u < audio.Count && entry.MainDataBegin > heldSinceGap;
                heldSinceGap += u < audio.Count && isThere ? MainDataBytes(entry) : 0;
                bool IsOtherMode(int v) => v >= 0 && v < audio.Count && audio[v] >= 0 && state.Build.Frames[audio[v]].Parsed.ChannelModeBits != entry.Parsed.ChannelModeBits;
                // "Checksum failed" where a check failed (the MP3 frame's CRC-16, this lossless frame's or a later one's), "damaged data" for every other ground.
                bool isReached = u < audio.Count && isBesideFailed[u];
                bool failsCheck = fails || isReached || (u < audio.Count && entry.FailsCrc) || (lossless is not null && isBeforeFailed[u - 1]);
                bool isDoubted = isThere && u < audio.Count && (entry.FailsCrc || entry.IsInDoubt || mp3.IsDamaged || isAcrossGap || IsOtherMode(u - 1) || IsOtherMode(u + 1) || IsDamagedAfter(state.Build.Frames, audio[u])
                    || isReached || stream.Proven?[u] == false);

                isDoubted |= lossless is not null && isBeforeFailed[u - 1];
                bool isSuspect = isDoubted || (isThere && u < audio.Count && mp3.ReadStalePosition);
                int tail = fails || isSuspect ? Mp3HdLentLayout.LineReach : 0;
                if (u > 0 && !hasResidual && sample < to)
                {
                    fails = true;
                    tail = Math.Max(tail, Mp3HdLentLayout.ResidualReach);
                }

                lent.Channel(0)[Mp3HdLentLayout.Tail] = tail;

                // What a failed or suspect unit wrote for later granules to read may be wrong. A stale position alone says nothing about what this unit wrote.
                if (fails || isDoubted)
                {
                    mp3.Lose();
                }

                int length = u < audio.Count ? (int)entry.Length : lossless?.Length ?? 0;
                if (bytes.Length < length)
                {
                    bytes = new byte[Math.Max(length, 2 * bytes.Length)];
                }

                if (u < audio.Count)
                {
                    state.Blocks.ReadInto(entry.Offset, bytes.AsSpan(0, length));
                }
                else
                {
                    stream.Payload.Read(stream.Frames[u - 1].Position, bytes.AsSpan(0, length));
                }

                MappedBytes? correction = null;
                if (u < audio.Count && lossless is { } paired)
                {
                    var coded = new byte[paired.Length];
                    stream.Payload.Read(paired.Position, coded);
                    correction = new MappedBytes(coded, stream.Payload.SpanOf(paired.Position, paired.Length).Offset);
                }

                session.Decode(new CodedFrame(new MappedBytes(bytes.AsMemory(0, length), file), u < audio.Count ? "Frame" : "Lossless Frame", sample, samples)
                {
                    IsWalked = true,
                    Correction = correction,
                    FailsChecksum = failsCheck || fails,
                    IsInDoubt = isSuspect,
                    FollowsGap = isPending,
                });
                isPending = false;
            }
        }
    }

    // The furthest back main_data_begin of 9 bits reaches (ISO/IEC 11172-3 2.4.2.7).
    private const int MaximumMainDataBegin = 511;

    // Per MP3 frame, whether it holds main data of a frame whose lossless check fails, or reads its main data from that frame's bytes. Damage in those bytes shows
    // where one of the two is read, and can pass the check of the other: a check is a few bits of one sum over lines that may cancel or be multiples of a power
    // of two.
    private static BitArray BesideFailed(ChunkedList<Entry> frames, List<int> audio, ChunkedList<Mp3HdFrame> lossless)
    {
        var marked = new BitArray(audio.Count);
        for (int u = 1; u < audio.Count && u - 1 < lossless.Count; u++)
        {
            if (audio[u] < 0 || !lossless[u - 1].HasCheck(Mp3HdCheck.Fails))
            {
                continue;
            }

            int begin = frames[audio[u]].MainDataBegin;
            for (int v = u - 1, held = 0; v >= 0 && held < begin && audio[v] >= 0; v--)
            {
                marked[v] = true;
                held += MainDataBytes(frames[audio[v]]);
            }

            for (int v = u + 1, held = 0; v < audio.Count && held < MaximumMainDataBegin && audio[v] >= 0; v++)
            {
                marked[v] |= frames[audio[v]].MainDataBegin > held;
                held += MainDataBytes(frames[audio[v]]);
            }
        }

        return marked;
    }

    // The bytes a Layer III frame adds to the main data, its own or of later frames.
    private static int MainDataBytes(in Entry frame) => (int)frame.Length - 4 - (frame.Parsed.IsProtected ? 2 : 0) - frame.DataLength;

    private static bool IsDamagedAfter(ChunkedList<Entry> frames, int index)
    {
        if (index + 1 >= frames.Count)
        {
            return false;
        }

        ref readonly Entry next = ref frames[index + 1];
        return next.IsGap || (!next.HasMainData && !next.IsTruncated && !next.IsVbrHeader);
    }

    // Per lossless frame, whether it has a granule without a check and a failed one follows, with only such frames between: the damage may start in the first of
    // them, as a zeroed frame has no check.
    internal static BitArray UncheckedBeforeFailed(ChunkedList<Mp3HdFrame> frames)
    {
        var marked = new BitArray(frames.Count);
        bool reaches = false;
        for (int i = frames.Count - 1; i >= 0; i--)
        {
            Mp3HdFrame frame = frames[i];
            bool isUnchecked = frame.HasCheck(Mp3HdCheck.Unchecked);
            marked[i] = isUnchecked && reaches;
            reaches = frame.HasCheck(Mp3HdCheck.Fails) || (isUnchecked && reaches);
        }

        return marked;
    }

    // The original's samples as far as the frames give them: the header's count less its start offset.
    private static long Mp3HdSamples(Mp3HdStream stream)
    {
        Mp3HdData data = stream.Data;
        long available = Math.Max(0, DecodedSamples(stream) - Mp3HdDelay - data.StartOffset);
        return Math.Clamp((data.SampleCount ?? 0) - data.StartOffset, 0, available);
    }

    // The samples of Mp3HdSamples that lie past the last MP3 frame of a cut stream.
    private static long Mp3HdSamplesPastMp3(Mp3HdStream stream)
    {
        long there = Math.Max(0, OutputSamples(stream.Audio.Count, 0) - Mp3HdDelay - stream.Data.StartOffset);
        return stream.IsWhole ? 0 : Math.Max(0, Mp3HdSamples(stream) - there);
    }
}
