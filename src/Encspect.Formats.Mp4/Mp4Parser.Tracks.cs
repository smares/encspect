using System.Globalization;
using Encspect.Core;

namespace Encspect.Formats.Mp4;

// Each audio track's samples, from its sample tables (ISO/IEC 14496-12 8.7: a chunk's samples lie
// one after another from its offset, stsc says how many each chunk holds, stsz how large each is)
// and then its fragments, are checked against the file and the mdat boxes and handed to the codec
// parser of their coding. Its timing is checked across mvhd, tkhd, mdhd and stts, and its encoder
// delay and padding are compared where the edit list and iTunSMPB both give them.
public sealed partial class Mp4Parser
{
    private static void RouteTracks(State state)
    {
        bool first = true;
        state.MdatIndex = [.. state.Mdats.OrderBy(m => m.Start)];
        foreach (Track track in state.Tracks)
        {
            if (track.Handler != "soun")
            {
                continue;
            }

            PlaceDescriptions(state, track);
            CheckTables(state, track);
            CheckDurations(state, track);
            Route(state, track, first);
            Gapless(state, track, first);
            first = false;
        }
    }

    // Where the samples of each of the track's sample descriptions lie: in this file, in an imda box of it, or elsewhere.
    private static void PlaceDescriptions(State state, Track track)
    {
        for (int i = 0; i < track.Entries.Count; i++)
        {
            if (ImdaPayload(state, track, track.Entries[i], null) is { } payload)
            {
                track.ImdaBases[(uint)i + 1] = payload;
            }
            else if (PlaceOf(track, track.Entries[i]) != DataPlace.ThisFile)
            {
                track.ElsewhereDescriptions.Add((uint)i + 1);
            }
        }
    }

    // The sample entry's coding as the codec route names it: MPEG-4 audio by its esds box's object
    // type (ISO/IEC 14496-1 Table 5, ISO/IEC 14496-14 6.7), QuickTime's ".mp3", AC-3 and E-AC-3
    // (ETSI TS 102 366 F.3, F.5), and DTS (ETSI TS 102 114 E.2.2.1, and object type 0xA9, which MediaInfo's
    // object type table (File_Mpeg4_Descriptors.cpp) gives for DTS). ALAC is read when the entry has its alac box, which holds the magic cookie that reading a frame needs.
    // A protected entry is read as the original format its sinf box names.
    private static string? CodecOf(SampleEntry entry) => entry.EffectiveFormat switch
    {
        "mp4a" => entry.ObjectType switch
        {
            0x40 or 0x66 or 0x67 or 0x68 => "aac",
            0x69 or 0x6B => "mpeg-audio",
            0xA9 => "dts",
            _ => null,
        },
        ".mp3" => "mpeg-audio",
        "alac" when entry.DecoderSpecificInfo is not null => "alac",
        "Opus" when entry.DecoderSpecificInfo is not null => "opus",
        "fLaC" when entry.DecoderSpecificInfo is not null => "flac",
        "mlpa" => "truehd",
        "ac-3" => "ac-3",
        "ec-3" => "e-ac-3",
        "dtsc" or "dtsh" or "dtsl" or "dtse" => "dts",
        _ when PcmOf(entry) is not null => PcmSamples,
        _ => null,
    };

    // The codec parser of PCM samples; its ID is not the decoder's ("pcm"), which Ogg's PCM mapping also names.
    private const string PcmSamples = "pcm-samples";

    private static void Route(State state, Track track, bool first)
    {
        string label = track.Id is { } id ? $"track {id}" : $"the track at 0x{track.Box.Offset:X}";
        if (track.Entries.Count == 0)
        {
            state.Findings.AddNow(Severity.Warning, "mp4.no-sample-description", $"The audio {label} has no sample description, so its samples are not analyzed.", track.Box);
            return;
        }

        (SampleEntry entry, bool isProtected, bool isEncrypted) = Decide(state, track);
        track.ReadEntry = entry;
        string? codec = CodecOf(entry);
        Func<SampleEntry, bool> isReadAlike = ReadAlikeWith(entry);
        bool isStatedForPart = false;
        for (int i = 0; i < track.Entries.Count; i++)
        {
            if (i % 4096 == 0)
            {
                state.Context.CancellationToken.ThrowIfCancellationRequested();
            }

            if (!isReadAlike(track.Entries[i]))
            {
                track.OtherDescriptions.Add((uint)i + 1);
            }
            // Only a description that samples use holds a part of the stream: an unused one says nothing about any.
            else if (!isStatedForPart && track.UsedDescriptions.Contains((uint)i + 1))
            {
                isStatedForPart = StatesOtherFigures(codec, entry, track.Entries[i]);
            }
        }

        if (isStatedForPart)
        {
            state.Findings.AddNow(Severity.Info, "mp4.description-figures-differ",
                $"The sample descriptions of {label} state different figures about its {entry.EffectiveFormat} stream ({(codec == "flac" ? "STREAMINFO: block and frame sizes, total samples, MD5" : "the largest frame")}), "
                + "each for its own part, so the stream is not checked against them.", entry.Node);
        }


        // The parsers of these codings read no encrypted stream: such a track stays a track named by its sample entry.
        if (isEncrypted && codec is "flac" or "truehd" or PcmSamples)
        {
            codec = null;
        }

        StreamProtection? protection = isProtected ? new StreamProtection { Scheme = SchemeOf(entry), IsEncrypted = isEncrypted, Systems = [.. state.Systems] } : null;
        for (int i = 0; i < track.Entries.Count; i++)
        {
            int reference = track.Entries[i].DataReferenceIndex;
            if (track.DataReferences is { } references && (reference < 1 || reference > references.Count))
            {
                Node described = track.Entries[i].Node;
                state.Findings.Add(Severity.Warning, "mp4.data-reference-index", described, times => times == 1
                    ? $"The sample description at 0x{described.Offset:X} names data reference {reference}, but the dref box holds {Counts.Number(references.Count)}; its samples are read from this file."
                    : $"{Counts.Number(times)} sample descriptions name data references that their dref boxes do not hold, first the one at 0x{described.Offset:X}; their samples are read from this file.");
            }

        }

        List<ByteRange> ranges = SampleRanges(state, track);
        if (codec is null)
        {
            string format = entry.EffectiveFormat;
            string what = format != "mp4a" ? $"{format} ({FormatName(format)})"
                : entry.ObjectType is { } type ? $"MPEG-4 audio of object type 0x{type:X2}" : "MPEG-4 audio without an esds box";
            string reason = entry.Channels > PcmCoding.MaxChannels ? $" (states {Counts.Number(entry.Channels)} channels, more than the {Counts.Number(PcmCoding.MaxChannels)} that are read as samples)" : string.Empty;
            state.Findings.AddNow(Severity.Info, "mp4.codec-not-analyzed", $"The audio {label} holds {(protection is null ? string.Empty : "protected ")}{what}{reason}, whose samples are not analyzed yet.", entry.Node);

            // A protected track is still a stream, described by its sample entry, so that its protection is reported; any other track
            // whose coding has no parser is shown as boxes only.
            if (protection is null)
            {
                return;
            }
        }

        if (ranges.Count == 0)
        {
            // Samples that are all elsewhere give no stream; that they are protected is still said.
            if (protection is not null && (track.ElsewhereDescriptions.Count > 0 || track.ElsewhereFragmentSamples.Count > 0))
            {
                ProtectionNotice(state, track, label, entry, protection, hasStream: false);
            }

            return;
        }

        // The samples' node goes into the mdat box that holds them all, or else directly into the
        // file's MP4 node, where it may span several mdat boxes.
        long start = ranges[0].Offset;
        long end = ranges[^1].End;
        Node? holder = FindMdat(state, start, end);
        Node parent = holder is not null && !state.Findings.IsDetached(holder) ? holder : state.File;
        long count = SampleCount(track) - track.OtherSamples;
        var samples = new Node($"Track {track.Id?.ToString(CultureInfo.InvariantCulture) ?? "?"} Samples", start, end - start, NodeValue.Integer(count, "samples", "sample"))
        {
            Ranges = ranges.Count > 1 ? ranges : null,
            Description = Explain.TrackSamples,
        };
        parent.Add(samples);
        int streams = state.Context.Streams.Count;
        if (protection is not null)
        {
            ProtectionNotice(state, track, label, entry, protection, hasStream: true);
        }

        if (protection is { IsEncrypted: true } || (protection is not null && codec is null))
        {
            RouteEncrypted(state, track, entry, codec, samples, ranges, first, protection.IsEncrypted, isScattered: false);
        }
        else if (codec == PcmSamples)
        {
            RoutePcm(state, track, entry, samples, ranges);
        }
        else if (codec == "mpeg-audio" && ranges.Count == 1 && track.AfterOtherSamples.Count == 0)
        {
            // MPEG audio in one stretch is read as the same bytes in a file would be.
            state.Context.ParseStream(codec, samples, state.Reader.Slice(start, end - start));
        }
        else if (codec is not null)
        {
            CodecConfiguration? configuration = null;
            if (entry.DecoderSpecificInfo is { } data && entry.DecoderSpecificInfoNode is { } node)
            {
                // The layout claim is about this track: the codec parser sees it, no other track does.
                IReadOnlyList<EncoderClaim> layout = codec == "aac" ? AppleEvidence(state, entry) : [];
                configuration = new CodecConfiguration(data, state.Findings.Resolve(node)) { IsVbr = IsVbr(state, entry, first), Claims = layout, IsWriterFromContainer = codec == "opus", IsStatedForPart = isStatedForPart };

                // Opus in MP4 trims the end by its edit list (the encapsulation, 4.4): what the track's samples hold after the edit is the end trimming, which the parser takes as the
                // padding of the last packets. The start is the pre-skip of the dOps box.
                if (codec == "opus" && !track.EndsInOtherSamples && EditPadding(state, track) is { } padding)
                {
                    configuration = configuration with { DiscardPadding = padding, DiscardPaddingFrames = 256, IsDiscardPaddingFromEditList = true };
                }
            }

            // Opus's identification header is the first packet, as in Matroska (the dOps box holds it, put together as the header), and FLAC's metadata blocks are
            // the first packets, one each (the dfLa box holds them).
            IEnumerable<MappedBytes> packets = codec == "opus" && entry.DecoderSpecificInfo is { } head ? Packets(state, track).Prepend(head)
                : codec == "flac" && entry.DecoderSpecificInfo is { } blocks ? FlacBlocks(blocks).Concat(Packets(state, track))
                : Packets(state, track);
            if (codec == "mpeg-audio")
            {
                // The MPEG audio parser keeps the packets' ranges and reads them again from the file.
                configuration = (configuration ?? new CodecConfiguration(MappedBytes.Opaque(ReadOnlyMemory<byte>.Empty, samples.Offset, samples.Offset), samples)) with { Source = state.Reader };
            }

            state.Context.ParsePackets(codec, samples, packets, configuration);
            if (codec == "mpeg-audio" && state.Context.Streams.Count == streams)
            {
                // A track whose samples cannot be placed is still a stream, described by its sample entry.
                RouteEncrypted(state, track, entry, codec, samples, ranges, first, isEncrypted: false, isScattered: true);
            }
        }

        if (protection is not null)
        {
            for (int i = streams; i < state.Context.Streams.Count; i++)
            {
                state.Context.UpdateStream(state.Context.Streams[i], state.Context.Streams[i] with { Protection = protection });
            }
        }

        CompareLayouts(state, entry, streams, label);
        CompareEntry(state, entry, codec, streams, label);

        // The tracks of one movie play at the same time, and so do the streams of one track that the codec parser reports as playing together
        // (the independent substreams of E-AC-3). Streams of one track that follow one another (a configuration change) are not marked: no one
        // number says that they follow each other and play beside the other tracks.
        List<StreamInfo> made = [.. state.Context.Streams.Skip(streams)];
        track.StreamRate = made.Count == 1 ? made[0].SampleRate : 0;
        bool isTogether = made.Count == 1 || (made.Count > 1 && made[0].PlaybackGroup is not null && made.All(s => s.PlaybackGroup == made[0].PlaybackGroup));
        foreach (StreamInfo stream in made)
        {
            state.Context.UpdateStream(stream, WithStated(track, WithUnkept(track, stream)) with { PlaybackGroup = isTogether ? 1 : null });
        }
    }

    // Where the payload of the imda box starts that the entry's data reference names (ISO/IEC 14496-12 8.7.2.3): by its identifier for an imdt entry, by the movie
    // fragment's sequence number for an snim one; null for another reference or where the file has no such box.
    private static long? ImdaPayload(State state, Track track, SampleEntry entry, uint? sequenceNumber)
    {
        uint? identifier = PlaceOf(track, entry) switch
        {
            DataPlace.ImdaById => track.ImdaReferences.TryGetValue(entry.DataReferenceIndex, out uint named) ? named : null,
            DataPlace.ImdaByFragment => sequenceNumber,
            _ => null,
        };
        if (identifier is not { } id)
        {
            return null;
        }

        return (state.ImdaPayloads ??= ImdaBoxes(state)).TryGetValue(id, out long start) ? start : null;
    }

    // The imda boxes are top-level boxes and may follow the moov and moof boxes that refer to them, so the file is walked for them.
    private static Dictionary<uint, long> ImdaBoxes(State state)
    {
        var boxes = new Dictionary<uint, long>();
        long position = state.Reader.Start;
        while (position < state.Reader.End && ReadHeader(state.Reader, position, state.Reader.End) is { } header && header.End > position)
        {
            state.Context.CancellationToken.ThrowIfCancellationRequested();
            if (header.Type == "imda" && header.PayloadStart + 4 <= header.End)
            {
                var fields = new BoxFields(state.Reader, header.PayloadStart, header.End);
                uint identifier = (uint)fields.Take(4);
                if (!boxes.TryAdd(identifier, header.PayloadStart))
                {
                    long at = position;
                    state.Findings.AddNow(Severity.Warning, "mp4.imda-identifier-repeated",
                        $"The imda box at 0x{at:X} has the identifier {identifier} of one before it, where ISO/IEC 14496-12 8.1.4.3 asks for different ones; the first is read.", state.File);
                }
            }

            position = header.End;
        }

        return boxes;
    }

    private static DataPlace PlaceOf(Track track, SampleEntry entry) =>
        track.DataReferences is { } places && entry.DataReferenceIndex >= 1 && entry.DataReferenceIndex <= places.Count ? places[entry.DataReferenceIndex - 1] : DataPlace.ThisFile;

    // The metadata blocks of a dfLa box, each a 4-byte header and its data, as the packets FLAC in Ogg and Matroska hand over: the last has the last-block flag, a block
    // the data cuts short is handed over as it is, and bytes after the last block are not metadata.
    private static IEnumerable<MappedBytes> FlacBlocks(MappedBytes data)
    {
        int position = 0;
        int length = data.Length;
        while (position < length)
        {
            ReadOnlySpan<byte> span = data.Span;
            if (length - position < 4)
            {
                yield return data.Slice(position, length - position);
                yield break;
            }

            int size = (int)Math.Min(4L + ((span[position + 1] << 16) | (span[position + 2] << 8) | span[position + 3]), length - position);
            bool isLast = (span[position] & 0x80) != 0;
            yield return data.Slice(position, size);
            if (isLast)
            {
                yield break;
            }

            position += size;
        }
    }

    // How the samples of an entry of PCM are laid out, from the entry's own fields: ISO/IEC 23003-5's ipcm and fpcm by their pcmC box, QuickTime's entries by their
    // four-character code, their sample size and their enda box (QuickTime File Format, Sound sample descriptions), and lpcm by the format flags of its version 2 description.
    // Null where the entry is none of these or states a layout that cannot be read as samples one after another.
    private static PcmCoding? PcmOf(SampleEntry entry)
    {
        int channels = entry.Channels;
        if (channels is < 1 or > PcmCoding.MaxChannels)
        {
            return null;
        }

        bool isBigByEnda = entry.IsLittleEndianByEnda != true;
        PcmLayout? layout = entry.EffectiveFormat switch
        {
            "ipcm" when entry.PcmConfiguration is { Bits: 16 or 24 or 32 } configuration => new PcmLayout(PcmEncoding.SignedInteger, !configuration.IsLittleEndian, configuration.Bits),
            "fpcm" when entry.PcmConfiguration is { Bits: 32 or 64 } configuration => new PcmLayout(PcmEncoding.Float, !configuration.IsLittleEndian, configuration.Bits),
            "sowt" when entry.SampleSize == 16 => new PcmLayout(PcmEncoding.SignedInteger, false, 16),
            "twos" when entry.SampleSize is 8 or 16 => new PcmLayout(PcmEncoding.SignedInteger, true, entry.SampleSize),
            "in24" => new PcmLayout(PcmEncoding.SignedInteger, isBigByEnda, 24),
            "in32" => new PcmLayout(PcmEncoding.SignedInteger, isBigByEnda, 32),
            "fl32" => new PcmLayout(PcmEncoding.Float, isBigByEnda, 32),
            "fl64" => new PcmLayout(PcmEncoding.Float, isBigByEnda, 64),
            "raw " when entry.SampleSize == 8 => new PcmLayout(PcmEncoding.UnsignedInteger, true, 8),
            "alaw" => new PcmLayout(PcmEncoding.ALaw, true, 8),
            "ulaw" => new PcmLayout(PcmEncoding.MuLaw, true, 8),
            "lpcm" => LpcmLayout(entry),
            _ => null,
        };
        if (layout is not { } found)
        {
            return null;
        }

        return new PcmCoding
        {
            Encoding = found.Encoding,
            IsBigEndian = found.IsBigEndian,
            ContainerBits = found.Bits,
            SampleRate = (int)Math.Min(Math.Max(Math.Round(entry.SampleRate), 0), int.MaxValue),
            ChannelLayout = entry.Layout is { } speakers && speakers.Count == channels && entry.IsLayoutInListedOrder ? speakers : null,
        };
    }

    private readonly record struct PcmLayout(PcmEncoding Encoding, bool IsBigEndian, int Bits);

    // Core Audio's flags of a linear PCM description (QuickTime File Format, Sound sample description version 2): float 1, big-endian 2, signed integer 4, packed 8,
    // aligned high 16, non-interleaved 32. Only samples of whole bytes that follow one another (packed, interleaved, one sample frame to a packet) are read.
    private static PcmLayout? LpcmLayout(SampleEntry entry)
    {
        if (entry.LpcmFormat is not { } format || (format.Flags & (16 | 32)) != 0 || format.FramesPerPacket != 1 || format.Bits is not (8 or 16 or 24 or 32 or 64)
            || format.BytesPerPacket != (ulong)entry.Channels * (format.Bits / 8))
        {
            return null;
        }

        bool isFloat = (format.Flags & 1) != 0;
        bool isBig = (format.Flags & 2) != 0;
        bool isSigned = (format.Flags & 4) != 0;
        int bits = (int)format.Bits;
        if (isFloat)
        {
            return bits is 32 or 64 ? new PcmLayout(PcmEncoding.Float, isBig, bits) : null;
        }

        return bits == 64 ? null : new PcmLayout(isSigned ? PcmEncoding.SignedInteger : PcmEncoding.UnsignedInteger, isBig, bits);
    }

    // PCM samples are no packets: the track's bytes go to the codec parser for PCM in slices of whole sample frames, read only if its decoder runs, and the parser
    // counts the samples from the bytes the track holds. The layout comes from the sample entry.
    private static void RoutePcm(State state, Track track, SampleEntry entry, Node samples, List<ByteRange> ranges)
    {
        PcmCoding coding = PcmOf(entry)!;
        long frameBytes = coding.FrameBytes(entry.Channels);

        // Every sample of one size that is not a whole number of sample frames: the entry's layout is not the one the samples have (ffmpeg 6.1.1 writes 24-bit samples in 3 bytes
        // and a pcmC box of 32 bits).
        long size = track.SampleSize != 0 ? track.SampleSize : track.Sizes is { Length: > 0 } sizes && sizes.All(s => s == sizes[0]) ? sizes[0] : 0;
        if (size > 0 && size % frameBytes != 0)
        {
            state.Findings.AddNow(Severity.Warning, "mp4.pcm-sample-size-differs",
                $"The samples of track {track.Id} are {Counts.Of(size, "byte", "bytes")} each, which is not a whole number of the {Counts.Of(frameBytes, "byte", "bytes")} that a sample frame of "
                + $"{Counts.Of(entry.Channels, "channel", "channels")} of {Counts.Number(coding.ContainerBits)} bits takes; the entry states that layout, so the samples are read as it says and their sample frames do not line up.", entry.Node);
        }

        long step = Math.Max(1, PcmFeed.SliceBytes / frameBytes) * frameBytes;
        IEnumerable<MappedBytes> Slices()
        {
            // A slice ends before samples that follow left-out ones, which it marks as following a gap.
            long[] gaps = [.. track.AfterOtherSamples];
            foreach (ByteRange range in ranges)
            {
                for (long at = range.Offset; at < range.End;)
                {
                    state.Context.CancellationToken.ThrowIfCancellationRequested();
                    int found = Array.BinarySearch(gaps, at);
                    int next = found >= 0 ? found + 1 : ~found;
                    long end = Math.Min(at + step, range.End);
                    end = next < gaps.Length ? Math.Min(end, gaps[next]) : end;
                    yield return MappedBytes.Read(state.Reader, [new ByteRange(at, end - at)], followsGap: found >= 0);
                    at = end;
                }
            }
        }

        var configuration = new CodecConfiguration(MappedBytes.Opaque(ReadOnlyMemory<byte>.Empty, samples.Offset, samples.Offset), entry.Node)
        {
            Pcm = coding,
            Format = new AudioFormat(0, entry.Channels, coding.SampleRate, 0, 0, coding.ContainerBits),
            DataBytes = ranges.Sum(r => r.Length),
        };
        state.Context.ParsePackets(PcmSamples, samples, Slices(), configuration);
    }

    // What the sample entry states against what the codec parser found in the samples, for the codings whose parsers read the stream's own figures: the
    // sample rate, the channels and, for FLAC, the bits of a sample. A rate the entry's 16.16 field cannot hold (above 65,535 Hz) is compared only where an srat box states it.
    private static void CompareEntry(State state, SampleEntry entry, string? codec, int streamsBefore, string label)
    {
        if (codec == "aac")
        {
            CompareAacChannels(state, entry, streamsBefore, label);
            return;
        }

        if (codec is not ("flac" or "truehd"))
        {
            return;
        }

        // FFmpeg writes the sampling rate of a Dolby TrueHD entry as a 32-bit integer where the field holds 16.16 fixed-point numbers, so the integer part reads 0.
        double stated = entry.EffectiveFormat == "mlpa" && !entry.HasSamplingRateBox && entry.SampleRate < 1 ? Math.Round(entry.SampleRate * 65536) : entry.SampleRate;
        // For FLAC the entry's fields are the codec's binding (the ISO/IEC 14496-3 style entry of the FLAC-in-ISOBMFF specification); for Dolby TrueHD the comparison rests on
        // ffmpeg's muxer, which states the stream's own, and the registration's rule was not read, so a difference is information, not a fault.
        Severity severity = codec == "truehd" ? Severity.Info : Severity.Warning;
        string caveat = codec == "truehd" ? " (Encspect compares them because ffmpeg's muxer writes the stream's own; the rule of Dolby's binding was not read)" : string.Empty;
        foreach (StreamInfo stream in state.Context.Streams.Skip(streamsBefore).ToList())
        {
            if (stated >= 1 && stream.SampleRate > 0 && (stream.SampleRate <= 65535 || entry.HasSamplingRateBox) && Math.Abs(stated - stream.SampleRate) >= 0.5)
            {
                string text = stated.ToString("#,0.###", CultureInfo.InvariantCulture);
                state.Findings.AddNow(severity, "mp4.sample-rate-differs",
                    $"The sample entry of {label} states a sample rate of {text} Hz, but its {stream.Codec} stream has {Counts.Number(stream.SampleRate)} Hz{caveat}.", entry.Node);
            }

            if (entry.Channels > 0 && stream.Channels > 0 && entry.Channels != stream.Channels)
            {
                state.Findings.AddNow(severity, "mp4.channels-differ",
                    $"The sample entry of {label} states {Counts.Of(entry.Channels, "channel", "channels")}, but its {stream.Codec} stream has {Counts.Number(stream.Channels)}{caveat}.", entry.Node);
            }

            if (codec == "flac" && entry.SampleSize > 0 && stream.BitsPerSample is > 0 and var bits && entry.SampleSize != bits)
            {
                state.Findings.AddNow(Severity.Warning, "mp4.bit-depth-differs",
                    $"The sample entry of {label} states samples of {Counts.Of(entry.SampleSize, "bit", "bits")}, but its {stream.Codec} stream has {bits}.", entry.Node);
            }
        }
    }

    // ISO/IEC 14496-12 12.2.3 lets a sample entry's channel count be ignored where the codec states its own configuration, so a difference is reported only where it
    // says something: (1) the stream is plain mono, with no SBR signaled or found and no implicit signaling left unread, so no parametric stereo can widen it and an
    // entry of more channels is the template default; (2) the entry is an AudioSampleEntryV1, whose channel count ISO/IEC 14496-12 requires to be correct, and the stream
    // establishes its count (plain AAC: the configuration's; parametric stereo found in the blocks: 2), in either direction. Mono SBR without parametric stereo found
    // is skipped there: decoders output one or two channels, so no count is settled. QuickTime's version 2 is not here: the QuickTime File Format text at hand (2001)
    // predates it. An entry of fewer channels than a stream of SBR or parametric stereo is the core's count, which version 0 allows. A stream whose blocks were not read
    // names "(no SBR signaled explicitly)" in its codec and is skipped, as is an encrypted one or one whose channels the parser did not establish.
    private static void CompareAacChannels(State state, SampleEntry entry, int streamsBefore, string label)
    {
        foreach (StreamInfo stream in state.Context.Streams.Skip(streamsBefore).ToList())
        {
            if (entry.Channels <= 0 || stream.Channels <= 0 || entry.Channels == stream.Channels || stream.Protection is { IsEncrypted: true }
                || stream.Codec.Contains("explicitly", StringComparison.Ordinal))
            {
                continue;
            }

            bool hasSbr = stream.Codec.Contains("SBR", StringComparison.Ordinal) || stream.Codec.StartsWith("HE-AAC", StringComparison.Ordinal);
            bool isPlainMono = stream.Channels == 1 && !hasSbr;
            bool isSettled = !(stream.Channels == 1 && hasSbr);
            if ((isPlainMono && entry.Channels > 1) || (entry.IsChannelCountBinding && isSettled))
            {
                state.Findings.AddNow(Severity.Info, "mp4.channels-differ",
                    $"The sample entry of {label} states {Counts.Of(entry.Channels, "channel", "channels")}, but the {stream.Codec} stream has {Counts.Number(stream.Channels)} (from its configuration, or from its blocks where they carry parametric stereo)"
                    + (entry.IsChannelCountBinding ? "; an AudioSampleEntryV1 states a channel count that must be correct (ISO/IEC 14496-12)." : "; the entry's count may be ignored where the codec states its own (ISO/IEC 14496-12 12.2.3)."), entry.Node);
            }
        }
    }

    // 8.6.6.1: without an mehd box, a last edit of duration 0 in a fragmented file stands for all samples of the movie and its fragments.
    private static bool IsOpenEdit(State state, List<Edit> edits, Edit edit) =>
        edit.SegmentDuration == 0 && state.Fragments > 0 && !state.HasMovieExtendsHeader && edits[^1] == edit;

    // The seconds the media holds after the one edit of a track that plays media, or null where there is no such edit or nothing is left after it.
    private static double? EditPadding(State state, Track track)
    {
        if (track.Edits is not { } edits || track.Timescale == 0 || state.MovieTimescale == 0)
        {
            return null;
        }

        Edit[] media = [.. edits.Where(e => e.MediaTime >= 0)];
        if (media.Length != 1 || media[0].Rate != 1 || IsOpenEdit(state, edits, media[0]))
        {
            return null;
        }

        ulong total = 0;
        foreach ((uint count, uint delta) in track.TimeToSample ?? [])
        {
            total += (ulong)count * delta;
        }

        long presented = (long)Math.Round(media[0].SegmentDuration * (double)track.Timescale / state.MovieTimescale, MidpointRounding.ToEven);
        long padding = (long)total - media[0].MediaTime - presented;
        return padding > 0 ? padding / (double)track.Timescale : null;
    }

    // The entries of the track's ludt box and items, after the codec's own; the host orders them.
    private static StreamInfo WithStated(Track track, StreamInfo stream) =>
        stream.Kind != StreamKind.Audio || (track.Stated.Items.Count == 0 && track.Stated.Omitted == 0)
            ? stream
            : stream with { StatedLevels = [.. stream.StatedLevels, .. track.Stated.Items], StatedLevelsOmitted = stream.StatedLevelsOmitted + track.Stated.Omitted };

    // The fragment samples past the cap on kept ones were never handed to the codec: their duration and bytes (from the runs' sizes and durations) are
    // added to the stream's figures.
    private static StreamInfo WithUnkept(Track track, StreamInfo stream)
    {
        if (track.UnkeptDuration == 0 || track.Timescale == 0)
        {
            return stream;
        }

        double extra = track.UnkeptDuration / (double)track.Timescale;
        double duration = stream.Duration + extra;
        return stream with
        {
            Duration = duration,
            Samples = stream.Samples + (long)Math.Round(extra * stream.SampleRate),
            AverageBitrate = stream.AverageBitrate is { } rate && duration > 0 ? ((rate * 1000 * stream.Duration) + (track.UnkeptBytes * 8.0)) / duration / 1000 : stream.AverageBitrate,
        };
    }

    // A protected track tells the reader so: its ciphertext is not read, or the scheme covers samples that are in the clear.
    private static void ProtectionNotice(State state, Track track, string label, SampleEntry entry, StreamProtection protection, bool hasStream)
    {
        if (protection.IsEncrypted)
        {
            state.Findings.AddNow(Severity.Info, "mp4.samples-encrypted",
                $"The samples of the audio {label} are encrypted ({InSentence(protection.Scheme)}), so their frames are not read{(hasStream ? "; the stream is described by its sample entry and sample tables" : string.Empty)}.", entry.Node);
        }
        else
        {
            state.Findings.AddNow(Severity.Info, "mp4.protected-samples-clear",
                $"The audio {label} is covered by {InSentence(protection.Scheme)}, but its key information says that no sample is protected: the tenc box sets the default to not protected, and nothing in the file says otherwise (no sample group that protects, no sample encryption box).", entry.Protection?.Encryption?.Node ?? entry.Node);
        }
    }

    // The stream of a track whose samples are encrypted, from the sample entry alone: the codec parser reads the configuration
    // (AAC's AudioSpecificConfig, AC-3's dac3 box) but is handed no packets; a codec without a configuration, or whose parser
    // reports no stream, gets a stream built here from the entry. The container's timing fills what the frames would have given.
    private static void RouteEncrypted(State state, Track track, SampleEntry entry, string? codec, Node samples, List<ByteRange> ranges, bool first, bool isEncrypted, bool isScattered)
    {
        double seconds = track.MediaDuration is { } units && track.Timescale > 0 && units != uint.MaxValue && units != ulong.MaxValue ? units / (double)track.Timescale : 0;
        int before = state.Context.Streams.Count;
        int nodes = samples.Children.Count;
        if (isEncrypted && codec is not null && entry.DecoderSpecificInfo is { } data && entry.DecoderSpecificInfoNode is { } node)
        {
            state.Context.ParsePackets(codec, samples, codec == "opus" ? [data] : [], new CodecConfiguration(data, state.Findings.Resolve(node))
            {
                AreSamplesEncrypted = true,
                IsVbr = IsVbr(state, entry, first),
                Duration = seconds > 0 ? seconds : null,
            });
        }

        if (state.Context.Streams.Count == before)
        {
            string name = StreamCodecName(entry);
            // The codec parser's node for the stream it read the configuration of, else one of our own.
            Node stream = samples.Children.Skip(nodes).FirstOrDefault(c => c.Kind == NodeKind.Stream) ?? samples.Add(new Node(name, samples.Offset, samples.Length, NodeValue.Text(isEncrypted ? "frames not read: encrypted" : isScattered ? "frames not read: samples not in one stretch" : "frames not read: coding not analyzed"))
            {
                Kind = NodeKind.Stream,
                Ranges = samples.Ranges,
                Description = isEncrypted ? Explain.EncryptedStream : isScattered ? Explain.ScatteredStream : Explain.UnanalyzedStream,
                Topic = isScattered ? null : Topics.CommonEncryption,
            });
            state.Context.AddStream(new StreamInfo
            {
                Nodes = [stream],
                Codec = name,
                SampleRate = (int)Math.Min(entry.SampleRate, int.MaxValue),
                Channels = entry.Channels,
            });
        }

        long bytes = ranges.Sum(r => r.Length);
        for (int i = before; i < state.Context.Streams.Count; i++)
        {
            StreamInfo stream = state.Context.Streams[i];
            if (stream.Duration > 0 || seconds <= 0)
            {
                continue;
            }

            state.Context.UpdateStream(stream, stream with
            {
                Duration = seconds,
                Samples = (long)Math.Round(seconds * stream.SampleRate),
                AverageBitrate = bytes * 8 / seconds / 1000,
            });
        }
    }

    // The software behind the AAC track, from the way it lays out the file. Every AAC file afconvert encoded on macOS 15.7
    // (59 files on each of arm64 and x86-64: AAC-LC including 5.1, HE-AAC, HE-AAC v2, AAC-LD and AAC-ELD, in M4A, M4B, MP4, 3GP and 3GP2)
    // has a DecoderConfigDescriptor whose stream type byte is 0x14, the reserved bit that ISO/IEC 14496-1 6.2.6.6
    // sets to 1 written as 0; all 85 esds boxes of the 86 other fixtures (ffmpeg, fdkaac, FAAC, MP4Box, hand-built) write 0x15. The M4A and M4B
    // files also carry an sbtd box in the sample entry, and all of them a free box that pads the audio data to a
    // 4,096-byte boundary (afconvert's --no-filler changed nothing in these files). The writer also gives the padding to
    // every copy of packets (afconvert -d 0, run 4) and the stream type byte 0x14 to a copy of an ADTS source (an M4A
    // source keeps its own esds, with 0x15), but never the sbtd box, which records the PCM source of an encode: none of the
    // copies has one. So the padding adds nothing beyond the byte in these data, and the byte tells the writer of the file
    // whether or not the writer encoded the audio:
    // - the byte with the padding names the writer, "Apple AudioToolbox", with low confidence;
    // - the byte with an sbtd box names the encoder, with medium confidence, in a claim of its own.
    // A remux by other software drops the traces and names nothing.
    private static IReadOnlyList<EncoderClaim> AppleEvidence(State state, SampleEntry entry)
    {
        if (entry.StreamTypeByte is not { } streamType || (streamType & 1) != 0 || (streamType >> 2) != 5)
        {
            return [];
        }

        string stream = $"a DecoderConfigDescriptor whose stream type byte is 0x{streamType:X2} (reserved bit 0)";
        var claims = new List<EncoderClaim>();
        if (entry.SourceBitDepthNode is not null)
        {
            claims.Add(new EncoderClaim("Apple AAC encoder (AudioToolbox)", state.Findings.Resolve(entry.SourceBitDepthNode),
                $"MP4 layout of Apple's AudioToolbox encoder: {stream} and an sbtd box in the sample entry, which records the PCM source of an encode", ClaimRole.Encoder)
            {
                Confidence = Confidence.Medium,
                IsLayout = true,
            });
        }

        if (state.HasPageAlignedMdat)
        {
            claims.Add(new EncoderClaim("Apple AudioToolbox", state.Findings.Resolve(entry.Node),
                $"MP4 layout of Apple's AudioToolbox file writer: {stream} and a free box that pads the audio data to a 4,096-byte boundary", ClaimRole.Writer)
            {
                IsLayout = true,
            });
        }

        return claims;
    }

    // What the file says about the bitrate: Apple's encoder records its mode in Encoding Params, and
    // ISO/IEC 14496-1 6.2.6.6.2 sets avgBitrate to 0 for a variable bitrate; another avgBitrate states no mode.
    private static bool? IsVbr(State state, SampleEntry entry, bool first)
    {
        if (first && state.EncodingParams is { Mode: { } mode })
        {
            return mode != 0;
        }

        return entry.AverageBitrate == 0 ? true : null;
    }

    private static long SampleCount(Track track) =>
        ((long?)track.Sizes?.Length ?? (track.SampleSize != 0 ? track.SampleCount : 0L)) + track.FragmentSamples.Count + track.EmptyFragmentSamples + track.UnkeptSamples;

    // The mdat or imda box that holds all of [start, end), by binary search over the boxes sorted by start; mdat boxes do not overlap, so the one that
    // starts last at or before start is the only candidate.
    private static Node? FindMdat(State state, long start, long end)
    {
        (long Start, long End, Node Node)[] index = state.MdatIndex;
        int low = 0;
        int high = index.Length - 1;
        int found = -1;
        while (low <= high)
        {
            int middle = low + ((high - low) / 2);
            if (index[middle].Start <= start)
            {
                found = middle;
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return found >= 0 && end <= index[found].End ? index[found].Node : null;
    }

    // How a walk over a track's sample tables is cut: the bytes of samples placed so far against the budget.
    private sealed class SampleWalk(long budget)
    {
        public long Budget => budget;

        public long Placed { get; set; }

        public bool IsOverBudget { get; set; }
    }

    // Every sample of the track in order, as offset, size and how many samples the entry stands
    // for: the chunks' samples, as far as stsz gives sizes and stsc and stco place them, then the
    // fragments'. With one size for every sample, stsz states a count that no table backs, up to
    // 2^32 in a few bytes; a chunk's samples past the end of the file are then one entry, and the samples
    // that lie in the file are cut by the walk's budget of bytes, so the work stays bounded by the file's size.
    // The samples that lie in the file add up to at most the walk's budget of bytes: the walk ends at the first sample that would pass it, since
    // samples of a valid file do not overlap and chunks that share bytes could otherwise yield billions of samples from a few bytes of tables.
    private static IEnumerable<(long Offset, long Size, long Count, bool? IsSync, uint Description, bool IsElsewhere, bool FollowsElsewhere)> Samples(Track track, long fileEnd, SampleWalk walk)
    {
        long sizes = (long?)track.Sizes?.Length ?? (track.SampleSize != 0 ? track.SampleCount : 0L);
        if (track.ChunkOffsets is { } offsets && track.SampleToChunk is { Count: > 0 } runs && sizes > 0)
        {
            long index = 0;
            int run = 0;
            for (int chunk = 0; chunk < offsets.Length && index < sizes; chunk++)
            {
                while (run + 1 < runs.Count && runs[run + 1].FirstChunk <= chunk + 1)
                {
                    run++;
                }

                // An offset too large to add to the imda box's start stays too large.
                long position = track.ImdaBases.TryGetValue(runs[run].Description, out long payload) ? payload + Math.Min(offsets[chunk], long.MaxValue / 2) : offsets[chunk];
                long inChunk = Math.Min(runs[run].Samples, sizes - index);
                if (track.ElsewhereDescriptions.Contains(runs[run].Description))
                {
                    // The chunk's offset counts in another file or an imda box, so it draws nothing on this file's bytes; its samples are one entry.
                    if (inChunk > 0)
                    {
                        yield return (0, 0, inChunk, null, runs[run].Description, true, false);
                        index += inChunk;
                    }

                    continue;
                }

                for (long i = 0; i < inChunk; i++)
                {
                    long size = track.Sizes is { } table ? table[index] : track.SampleSize;
                    bool isInFile = position >= 0 && position <= fileEnd - size;

                    // A sample whose first byte is in the file but which the file ends inside is placed with the bytes present.
                    bool isPartial = !isInFile && position >= 0 && position < fileEnd && size > 0;
                    if (track.Sizes is null && !isInFile && !isPartial)
                    {
                        yield return (position, size, inChunk - i, null, runs[run].Description, false, false);
                        index += inChunk - i;
                        break;
                    }

                    if (isInFile || isPartial)
                    {
                        long present = isInFile ? size : fileEnd - position;
                        if (walk.Placed + present > walk.Budget)
                        {
                            walk.IsOverBudget = true;
                            yield break;
                        }

                        walk.Placed += present;
                    }

                    yield return (position, size, 1, null, runs[run].Description, false, false);
                    position += size;
                    index++;
                }
            }
        }

        for (int i = 0; i < track.FragmentSamples.Count; i++)
        {
            FragmentSample sample = track.FragmentSamples[i];
            yield return (sample.Offset, sample.Size, 1, sample.IsSync, sample.Description, false, sample.FollowsElsewhere);
        }
    }

    private static bool InFile(State state, (long Offset, long Size) sample) =>
        sample.Offset >= state.Reader.Start && sample.Size >= 0 && sample.Offset <= state.Reader.End - sample.Size;

    // The bytes of the sample that the file holds: all of them, or up to its end where the file ends inside the sample (its first byte is there),
    // or none where it starts outside the file.
    private static long Present(State state, (long Offset, long Size) sample) =>
        InFile(state, sample) ? sample.Size
        : sample.Offset >= state.Reader.Start && sample.Offset < state.Reader.End && sample.Size > 0 ? state.Reader.End - sample.Offset
        : 0;

    // The file ranges the track's samples cover, merged and in file order. Samples outside the file
    // are reported and left out; samples outside every mdat box are reported but still read.
    private static List<ByteRange> SampleRanges(State state, Track track)
    {
        var ranges = new List<ByteRange>();
        long outside = 0;
        long beforeData = 0;
        long outsideMdat = 0;
        long empty = 0;
        var other = new SortedDictionary<uint, long>();
        (long Offset, long Size)? firstOutside = null;
        (long Offset, long Size)? firstBeforeData = null;
        (long Offset, long Size)? firstOutsideMdat = null;
        (long Offset, long Size)? firstCut = null;
        long index = 0;
        long accepted = 0;
        track.SampleBudget = state.SampleBytesLeft;
        var walk = new SampleWalk(track.SampleBudget);
        bool isAfterOther = false;
        var elsewhere = new SortedDictionary<uint, long>(track.ElsewhereFragmentSamples);
        foreach ((long Offset, long Size, long Count, bool? IsSync, uint Description, bool IsElsewhere, bool FollowsElsewhere) entry in Samples(track, state.Reader.End, walk))
        {
            if (index++ % 4096 == 0)
            {
                state.Context.CancellationToken.ThrowIfCancellationRequested();
            }

            isAfterOther |= entry.FollowsElsewhere;
            if (entry.IsElsewhere)
            {
                elsewhere[entry.Description] = elsewhere.GetValueOrDefault(entry.Description) + entry.Count;
                track.OtherSamples += entry.Count;
                isAfterOther = true;
                track.EndsInOtherSamples = true;
                continue;
            }

            accepted += entry.Count;
            if (track.OtherDescriptions.Contains(entry.Description))
            {
                other[entry.Description] = other.GetValueOrDefault(entry.Description) + entry.Count;
                track.OtherSamples += entry.Count;
                isAfterOther = true;
                track.EndsInOtherSamples = true;
                continue;
            }

            track.EndsInOtherSamples = false;

            (long Offset, long Size) sample = (entry.Offset, entry.Size);
            long present = Present(state, sample);
            if (present == 0 && sample.Size > 0 && sample.Offset < state.Reader.Start)
            {
                beforeData += entry.Count;
                firstBeforeData ??= sample;
                continue;
            }

            if (present == 0 && sample.Size > 0)
            {
                outside += entry.Count;
                firstOutside ??= sample;
                continue;
            }

            if (sample.Size == 0)
            {
                empty++;
                continue;
            }

            if (present < sample.Size)
            {
                // The sample reaches past the file's end: it lies partly outside the file (mp4.sample-outside-file) and is analyzed as far as it goes.
                outside++;
                firstOutside ??= sample;
                firstCut ??= sample;
            }

            if (FindMdat(state, sample.Offset, sample.Offset + present) is null)
            {
                outsideMdat++;
                firstOutsideMdat ??= sample;
            }

            if (isAfterOther && ranges.Count > 0)
            {
                track.AfterOtherSamples.Add(sample.Offset);
            }

            isAfterOther = false;
            if (ranges.Count > 0 && ranges[^1].End == sample.Offset)
            {
                ranges[^1] = ranges[^1] with { Length = ranges[^1].Length + present };
            }
            else
            {
                ranges.Add(new ByteRange(sample.Offset, present));
            }
        }

        track.EndsInOtherSamples |= track.HasElsewhereSinceSample;
        state.SampleBytesLeft -= walk.Placed;
        empty += track.EmptyFragmentSamples;
        Node table = track.ChunkOffsetNode ?? track.Box;
        if (walk.IsOverBudget)
        {
            state.Findings.AddNow(Severity.Warning, "mp4.samples-overlap",
                $"The samples of track {track.Id} add up to more bytes than the file has left for them, so some lie over others (the chunks share bytes); the {Samples(accepted)} before the first one past that are analyzed, the rest are not.", table);
        }

        if (elsewhere.Count > 0)
        {
            ElsewhereNotice(state, track, elsewhere);
        }

        if (other.Count > 0)
        {
            SampleEntry read = track.ReadEntry!;
            // The message names the first few descriptions and counts the rest, as a file can hold thousands.
            const int Named = 3;
            var parts = other.Take(Named).Select(o => $"{Samples(o.Value)} {Counts.Agree(o.Value, "uses", "use")} description {o.Key} ({track.Entries[(int)o.Key - 1].EffectiveFormat})").ToList();
            if (other.Count > Named)
            {
                long rest = other.Skip(Named).Sum(o => o.Value);
                parts.Add($"{Samples(rest)} {Counts.Agree(rest, "uses", "use")} {Counts.Number(other.Count - Named)} more");
            }

            state.Findings.AddNow(Severity.Warning, "mp4.mixed-sample-descriptions",
                $"Track {track.Id} is read by sample description {track.Entries.IndexOf(read) + 1} ({read.EffectiveFormat}); {string.Join(" and ", parts)}, whose coding or configuration differs, so {Counts.Agree(other.Values.Sum(), "that sample is", "those samples are")} not analyzed.",
                track.Entries[(int)other.Keys.First() - 1].Node);
        }

        if (firstBeforeData is { } early)
        {
            state.Findings.AddNow(Severity.Warning, "mp4.sample-outside-file",
                $"{Samples(beforeData)} of track {track.Id} {Counts.Agree(beforeData, "lies", "lie")} before the MP4 data, the first at 0x{early.Offset:X} with {Counts.Of(early.Size, "byte", "bytes")}; "
                + $"{Counts.Agree(beforeData, "it is", "they are")} not analyzed.{UnmovedOffsets(state, early.Offset)}", table);
        }

        if (firstOutside is { } cut)
        {
            state.Findings.AddNow(Severity.Warning, "mp4.sample-outside-file",
                $"{Samples(outside)} of track {track.Id} {Counts.Agree(outside, "lies", "lie")} outside the file, the first at 0x{cut.Offset:X} with {Counts.Of(cut.Size, "byte", "bytes")}; "
                + (firstCut is { } partial
                    ? $"the sample at 0x{partial.Offset:X} starts in the file, so it is analyzed as far as the file goes and its samples are lost; the others are not analyzed."
                    : "they are not analyzed."), table);
        }

        if (empty > 0)
        {
            state.Findings.AddNow(Severity.Warning, "mp4.empty-samples", $"{Samples(empty)} of track {track.Id} {Counts.Agree(empty, "has", "have")} a size of 0 bytes; {Counts.Agree(empty, "it is", "they are")} not analyzed.", track.SampleSizeNode ?? track.Box);
        }

        if (firstOutsideMdat is { } stray)
        {
            state.Findings.AddNow(Severity.Warning, "mp4.sample-outside-mdat",
                $"{Samples(outsideMdat)} of track {track.Id} {Counts.Agree(outsideMdat, "lies", "lie")} outside every mdat box, the first at 0x{stray.Offset:X}.{UnmovedOffsets(state, stray.Offset)}", table);
        }

        ranges.Sort((a, b) => a.Offset.CompareTo(b.Offset));
        var merged = new List<ByteRange>();
        foreach (ByteRange range in ranges)
        {
            if (merged.Count > 0 && range.Offset <= merged[^1].End)
            {
                merged[^1] = merged[^1] with { Length = Math.Max(merged[^1].End, range.End) - merged[^1].Offset };
            }
            else
            {
                merged.Add(range);
            }
        }

        return merged;
    }

    // The samples of a track that are not in this file, by sample description, with why for each of the first few.
    private static void ElsewhereNotice(State state, Track track, SortedDictionary<uint, long> elsewhere)
    {
        const int Named = 3;
        SampleEntry? Described(uint description) => description >= 1 && description <= track.Entries.Count ? track.Entries[(int)description - 1] : null;
        var reasons = elsewhere.Keys.Take(Named).Select(description =>
        {
            SampleEntry? entry = Described(description);
            return (entry is null ? DataPlace.ThisFile : PlaceOf(track, entry)) switch
            {
                DataPlace.OtherFile => $"data reference {entry!.DataReferenceIndex}, which sample description {description} uses, names another file (a url or urn entry without the same-file flag)",
                DataPlace.ImdaById => $"data reference {entry!.DataReferenceIndex}, which sample description {description} uses, names an imda box (an imdt entry) that the file does not have",
                DataPlace.ImdaByFragment => $"data reference {entry!.DataReferenceIndex}, which sample description {description} uses, names the imda boxes of the movie fragments (an snim entry), of which none has the fragment's sequence number or the sample is in no fragment",
                _ => $"those of sample description {description} continue from the data of a track fragment that is not in this file",
            };
        }).ToList();
        if (elsewhere.Count > Named)
        {
            reasons.Add($"{Counts.Number(elsewhere.Count - Named)} more sample descriptions have such samples too");
        }

        long count = elsewhere.Values.Sum();
        state.Findings.AddNow(Severity.Info, "mp4.samples-elsewhere",
            $"{Samples(count)} of track {track.Id} {Counts.Agree(count, "is", "are")} not read: {string.Join("; ", reasons)}.", Described(elsewhere.Keys.First())?.Node ?? track.Box);
    }

    // Chunk offsets count from the start of the file the data reference names (ISO/IEC 14496-12, 8.7.5), here this one, so bytes added in front of the MP4 data move the audio and not them: the sentence
    // that says so, where a stray sample's offset counted from the MP4 data's start lies in an mdat box, or nothing.
    private static string UnmovedOffsets(State state, long offset)
    {
        long before = state.Reader.Start;
        return before > 0 && FindMdat(state, offset + before, offset + before + 1) is not null
            ? $" Chunk offsets count from the start of the file, and {Counts.Of(before, "byte", "bytes")} stand before the MP4 data: {Counts.Number(before)} bytes further on, that sample lies in an mdat box, as where a tag such as ID3v2 was put in front and the offsets were not moved."
            : string.Empty;
    }

    private static string Samples(long count) => count == 1 ? "1 sample" : $"{Counts.Number(count)} samples";

    private static IEnumerable<MappedBytes> Packets(State state, Track track)
    {
        long index = 0;

        // The sample's number from 1, for the stss box; the samples of a table come first and the fragments' after them, which state their own flags.
        long number = 1;
        bool isGap = false;
        RollTable? rolls = track.FragmentSamples.Count == 0 ? RollTable.Of(track) : null;
        uint[]? sync = track.SyncSamples is { } listed ? [.. listed.Order()] : null;
        long tableSamples = (long?)track.Sizes?.Length ?? (track.SampleSize != 0 ? track.SampleCount : 0L);
        foreach ((long Offset, long Size, long Count, bool? IsSync, uint Description, bool IsElsewhere, bool FollowsElsewhere) entry in Samples(track, state.Reader.End, new SampleWalk(track.SampleBudget)))
        {
            (long Offset, long Size) sample = (entry.Offset, entry.Size);
            if (index++ % 4096 == 0)
            {
                state.Context.CancellationToken.ThrowIfCancellationRequested();
            }

            // A sample of the sample table is a sync sample where the stss box lists it, and every one is where there is no such box (8.6.2); a fragment's samples state it themselves.
            bool isSyncByDefault = entry.IsSync is null && !track.HasSyncSampleBox && number <= tableSamples;
            bool? isSync = entry.IsSync ?? (sync is not null ? Array.BinarySearch(sync, (uint)Math.Min(number, uint.MaxValue)) >= 0 : isSyncByDefault ? true : null);
            number += entry.Count;
            int? roll = rolls?.Next(entry.Count);
            isGap |= entry.FollowsElsewhere;
            if (entry.IsElsewhere || track.OtherDescriptions.Contains(entry.Description))
            {
                // A sample of another coding, or one that is not in this file, is not the codec's: what follows it follows a gap.
                isGap = true;
                continue;
            }

            long present = Present(state, sample);
            if (present > 0)
            {
                // A sample the file ends inside is handed with the bytes present, flagged as cut: the codec's own syntax cannot show it. One after samples that lie outside the file
                // follows a gap.
                yield return MappedBytes.Read(state.Reader, [new ByteRange(sample.Offset, present)], isCut: present < sample.Size, isSyncSample: isSync, followsGap: isGap, rollDistance: roll, isSyncSampleByDefault: isSyncByDefault);
                isGap = false;
            }
            else if (sample.Size > 0 || entry.Count > 1)
            {
                isGap = true;
            }
        }
    }

    // The roll distance of each sample of a track whose sample table has an audio pre-roll group (sgpd of type prol, with sbgp or csgp or a default group): the distance of the
    // description the sample's run names, else of the default one, and 0 for a sample of index 0 (it needs no pre-roll).
    private sealed class RollTable
    {
        private readonly int[] _distances;
        private readonly GroupRuns? _runs;
        private readonly uint _fallback;
        private int _run;
        private long _used;

        private RollTable(int[] distances, GroupRuns? runs, uint fallback)
        {
            _distances = distances;
            _runs = runs;
            _fallback = fallback;
        }

        public static RollTable? Of(Track track)
        {
            int[] distances = [.. track.Rolls.Where(r => r.Type == "prol").Select(r => r.Distance)];
            bool isUnknown = track.PreRollRuns is { IsComplete: false } || (track.PreRollRuns is null && track.HasUnreadCompactGroups);
            return distances.Length > 0 && !isUnknown && (track.PreRollRuns is not null || track.PreRollDefault > 0) ? new RollTable(distances, track.PreRollRuns, track.PreRollDefault) : null;
        }

        // The distance of the next sample, after which count samples are used up (the sample and, for a run of samples that lie nowhere, the others).
        public int? Next(long count)
        {
            Skip(0);
            uint index = _runs is not null && _run < _runs.Count ? _runs.Index(_run, _used) : _fallback;
            Skip(count);
            return index > 0 && index <= _distances.Length ? _distances[index - 1] : 0;
        }

        private void Skip(long count)
        {
            while (_runs is not null && _run < _runs.Count)
            {
                long left = _runs.Samples(_run) - _used;
                if (count < left)
                {
                    _used += count;
                    return;
                }

                count -= left;
                _used = 0;
                _run++;
            }
        }
    }

    // The tables must agree on the number of samples: stsz lists them, stts gives each a duration,
    // and stsc with stco places them in chunks (8.6.1.2, 8.7.3, 8.7.4, 8.7.5).
    private static void CheckTables(State state, Track track)
    {
        string label = $"track {track.Id}";
        long sized = (long?)track.Sizes?.Length ?? (track.SampleSize != 0 ? track.SampleCount : 0L);
        if (track.SampleSizeNode is { } stsz && track.TimeToSample is { } stts)
        {
            long timed = stts.Sum(e => (long)e.Count);
            if (timed != sized)
            {
                state.Findings.AddNow(Severity.Warning, "mp4.sample-count-mismatch",
                    $"The stts box of {label} gives durations to {Counts.Of(timed, "sample", "samples")}, its {stsz.Name} box sizes {Counts.Number(sized)}.", track.TimeToSampleNode!);
            }
        }

        if (track.SampleToChunk is { } runs && track.ChunkOffsets is { } offsets && track.SampleToChunkNode is { } stsc)
        {
            long placed = 0;
            for (int run = 0; run < runs.Count; run++)
            {
                (uint firstChunk, uint samples, uint description) = runs[run];
                if (firstChunk == 0 || (run > 0 && firstChunk <= runs[run - 1].FirstChunk) || (run == 0 && firstChunk != 1))
                {
                    state.Findings.AddNow(Severity.Warning, "mp4.stsc-order",
                        $"Entry {run + 1} of the stsc box of {label} starts at chunk {Counts.Number(firstChunk)}; the first entry must start at chunk 1 and each later one after the one before.", stsc);
                    break;
                }

                if (description == 0 || description > track.Entries.Count)
                {
                    state.Findings.AddNow(Severity.Warning, "mp4.sample-description-index",
                        $"Entry {run + 1} of the stsc box of {label} refers to sample description {description}, but the stsd box holds {track.Entries.Count}.", stsc);
                }

                if (firstChunk > offsets.Length)
                {
                    state.Findings.AddNow(Severity.Info, "mp4.stsc-chunk-past-end",
                        $"Entry {run + 1} of the stsc box of {label} starts at chunk {Counts.Number(firstChunk)}, but the chunk offset box holds {offsets.Length}; no sample uses it, so neither does its sample description.", stsc);
                }

                long last = run + 1 < runs.Count ? Math.Min(runs[run + 1].FirstChunk - 1L, offsets.Length) : offsets.Length;
                placed += Math.Max(0, last - firstChunk + 1) * (long)samples;
            }

            if (placed != sized && track.SampleSizeNode is not null)
            {
                state.Findings.AddNow(Severity.Warning, "mp4.chunk-sample-mismatch", placed < sized
                    ? $"The chunks of {label} hold {Counts.Of(placed, "sample", "samples")}, but stsz sizes {Counts.Number(sized)}; the {Counts.Of(sized - placed, "sample", "samples")} after them {Counts.Agree(sized - placed, "has", "have")} no place in the file."
                    : $"The chunks of {label} hold {Counts.Of(placed, "sample", "samples")}, but stsz sizes only {Counts.Number(sized)}.", stsc);
            }
        }
    }

    // mdhd's duration is compared with the sum of the media's sample durations (8.4.2.3 recommends the latest composition time plus that sample's duration,
    // which is that sum without composition offsets); tkhd's is the track's
    // presentation, in the movie's timescale: the edit list's segments where there is one, else the
    // media's duration (8.3.2.3).
    private static void CheckDurations(State state, Track track)
    {
        // 8.3.2.3: all ones is for a track whose duration cannot be determined: a repeated edit list, or no edit list and no mdhd duration.
        if (track.TrackDuration is { } stated && IsIndefinite(stated) && track.TrackHeader is { } header && !track.IsEditListRepeated
            && !(track.Edits is not { Count: > 0 } && track.MediaDuration is { } unknown && IsIndefinite(unknown)))
        {
            state.Findings.AddNow(Severity.Info, "mp4.tkhd-duration-indefinite",
                $"The tkhd box of track {track.Id} gives an indefinite duration (all ones), which ISO/IEC 14496-12 8.3.2.3 allows for an edit list that repeats, or without an edit list where the mdhd duration is all ones too.", header);
        }

        if (track.TimeToSample is not { } stts || track.MediaHeader is not { } mdhd || state.Fragments > 0)
        {
            return;
        }

        ulong total = 0;
        foreach ((uint count, uint delta) in stts)
        {
            total += (ulong)count * delta;
        }

        string label = $"track {track.Id}";
        // 8.4.2.3 recommends the end of the last sample composed, so a duration with the composition offsets of ctts is as good as one without them.
        if (track.MediaDuration is { } media && media != total && !IsIndefinite(media) && media != CompositionEnd(track))
        {
            state.Findings.AddNow(Severity.Warning, "mp4.duration-mismatch",
                $"The mdhd box of {label} gives a duration of {BoxFields.DurationText(media, track.Timescale)}, but its samples' durations in stts add up to {BoxFields.DurationText(total, track.Timescale)}.", mdhd);
        }

        if (track.Timescale == 0 || state.MovieTimescale == 0 || track.TrackDuration is not { } presented || track.TrackHeader is not { } tkhd
            || track.MediaDuration is not { } mediaDuration)
        {
            return;
        }

        // A duration of all ones is indefinite, and a repeated edit list may make the track longer than its edits (8.6.6.3).
        bool hasEdits = track.Edits is { Count: > 0 };
        if (track.IsEditListRepeated || IsIndefinite(presented) || (!hasEdits && IsIndefinite(mediaDuration)))
        {
            return;
        }

        double expected = track.Edits is { Count: > 0 } edits
            ? edits.Sum(e => (double)e.SegmentDuration)
            : mediaDuration * (double)state.MovieTimescale / track.Timescale;
        if (Math.Abs(presented - expected) > 1)
        {
            state.Findings.AddNow(Severity.Warning, "mp4.duration-mismatch",
                $"The tkhd box of {label} gives a duration of {BoxFields.DurationText(presented, state.MovieTimescale)}, but its {(track.Edits is { Count: > 0 } ? "edit list comes" : "media's duration comes")} to {(expected / state.MovieTimescale).ToString("N3", CultureInfo.InvariantCulture)} s.", tkhd);
        }
    }

    // The largest composition time plus its sample's duration, from the stts and ctts runs walked side by side; null without a ctts box.
    private static ulong? CompositionEnd(Track track)
    {
        if (track.CompositionOffsets is not { } offsets || track.TimeToSample is not { } durations)
        {
            return null;
        }

        long end = 0;
        long time = 0;
        int run = 0;
        long left = offsets.Count > 0 ? offsets[0].Count : 0;
        foreach ((uint count, uint delta) in durations)
        {
            long rest = count;
            while (rest > 0)
            {
                while (left == 0 && run + 1 < offsets.Count)
                {
                    left = offsets[++run].Count;
                }

                // Samples past the last ctts run have no offset.
                long taken = left == 0 ? rest : Math.Min(rest, left);
                long offset = left == 0 ? 0 : offsets[run].Offset;
                time = (long)Math.Min((double)time + ((double)taken * delta), long.MaxValue / 4);
                end = Math.Max(end, time + offset);
                left -= left == 0 ? 0 : taken;
                rest -= taken;
            }
        }

        return (ulong)Math.Max(end, 0);
    }

    // The media of a fragmented track: what mdhd holds before the fragments and what the fragments add, or the end of their timeline where that is later.
    private static ulong FragmentedDuration(Track track) =>
        Math.Max(Saturate(track.MediaDuration is { } initial && !IsIndefinite(initial) ? initial : 0, track.FragmentDuration), track.FragmentEnd);

    // A duration of all ones, in the box's 32 or 64 bits.
    private static bool IsIndefinite(ulong duration) => duration is uint.MaxValue or ulong.MaxValue;

    // What the edit list, the roll groups and iTunSMPB say about the encoder delay and padding, under
    // the trak box, and a warning where the edit list and iTunSMPB disagree. Both count in the media's
    // timescale, which is the sample rate for AAC LC and, as fdkaac writes HE-AAC, the core's rate.
    private static void Gapless(State state, Track track, bool first)
    {
        GaplessInfo? smpb = first ? state.Smpb : null;
        var nodes = new List<Node>();
        Node Cover(string name, NodeValue value, string description) =>
            new(name, track.Box.Offset, track.Box.Length, value) { Description = description, Topic = Topics.EditListsAndPriming };
        NodeValue Units(long count) => NodeValue.Integer(count, "samples", "sample");
        if (track.MediaDuration is { } mediaUnits && mediaUnits != uint.MaxValue && mediaUnits != ulong.MaxValue && track.Timescale > 0
            && (mediaUnits > 0 || state.Fragments == 0))
        {
            // The statement is the media's duration in its timescale; its samples are counted at the stream's output rate, which for HE-AAC is twice the
            // core rate the timescale usually is, and are the same without the edit list's trims.
            double rate = track.StreamRate > 0 ? track.StreamRate : (track.ReadEntry ?? track.Entries.FirstOrDefault())?.SampleRate ?? 0;
            ContainerLength.AddDuration(new Node("Gapless", 0, 0), (name, value, description) => { Node made = Cover(name, value!, description); nodes.Add(made); return made; },
                mediaUnits / (double)track.Timescale, rate, Explain.ContainerSamples, Explain.ContainerDuration);
        }

        ulong total = 0;
        foreach ((uint count, uint delta) in track.TimeToSample ?? [])
        {
            total += (ulong)count * delta;
        }

        long? editDelay = null;
        long? editPadding = null;
        if (track.Edits is { } edits && track.EditListNode is { } elst)
        {
            CheckEdits(state, track, edits, elst);
            // 8.6.6: an empty edit (media time -1) at the start of the list delays the media in the presentation; the movie's timescale counts it.
            double leading = 0;
            foreach (Edit empty in edits.TakeWhile(e => e.MediaTime == -1))
            {
                leading += empty.SegmentDuration;
            }

            if (leading > 0 && state.MovieTimescale > 0 && track.Timescale > 0 && leading * track.Timescale / state.MovieTimescale < long.MaxValue / 2.0)
            {
                nodes.Add(Cover("Start Offset", Units((long)Math.Round(leading * track.Timescale / state.MovieTimescale, MidpointRounding.ToEven)), Explain.EditLeadingEmpty));
            }

            Edit[] media = edits.Where(e => e.MediaTime >= 0).ToArray();
            if (media.Length == 1 && track.Timescale > 0 && state.MovieTimescale > 0)
            {
                Edit edit = media[0];
                bool isOpen = IsOpenEdit(state, edits, edit);
                // An open edit lasts as long as the samples do (8.6.6.1): those of the tables and of the fragments' runs. A rate other than 1
                // (a dwell or another speed, 8.6.6.3) says nothing about how many samples are presented.
                long presented = isOpen
                    ? (long)Math.Min(Saturate(total, track.FragmentDuration), long.MaxValue) - edit.MediaTime
                    : (long)Math.Round(edit.SegmentDuration * (double)track.Timescale / state.MovieTimescale, MidpointRounding.ToEven);
                editDelay = edit.MediaTime;
                nodes.Add(Cover("Encoder Delay (Edit List)", Units(edit.MediaTime), Explain.EditDelay));
                if (edit.Rate == 1 && (!isOpen || presented > 0))
                {
                    nodes.Add(Cover("Samples (Edit List)", Units(presented), Explain.EditSamples));
                }

                if (edit.Rate == 1 && !isOpen && total > 0 && (long)total - edit.MediaTime - presented is var padding and >= 0)
                {
                    editPadding = padding;
                    nodes.Add(Cover("Encoder Padding (Edit List)", Units(padding), Explain.EditPadding));
                }
            }
        }

        foreach ((string type, int distance, Node _) in track.Rolls)
        {
            nodes.Add(Cover(type == "prol" ? "Pre-Roll Distance" : "Roll Distance", NodeValue.Integer(distance, "samples", "sample"), type == "prol" ? Explain.GaplessPreRoll : Explain.GaplessRoll));
        }

        if (smpb is not null)
        {
            nodes.Add(Cover("Encoder Delay (iTunSMPB)", Units(smpb.Delay), Explain.SmpbGaplessDelay));
            nodes.Add(Cover("Samples (iTunSMPB)", Units(smpb.Samples), Explain.SmpbGaplessSamples));
            nodes.Add(Cover("Encoder Padding (iTunSMPB)", Units(smpb.Padding), Explain.SmpbGaplessPadding));
            long sum = smpb.Delay + smpb.Samples + smpb.Padding;
            // Apple's lossless writer shortens the last packet by the padding, so the track lasts delay plus samples.
            bool lossless = (track.ReadEntry ?? track.Entries.FirstOrDefault())?.EffectiveFormat == "alac";
            if (total > 0 && state.Fragments == 0 && (ulong)sum != total && !(lossless && (ulong)(sum - smpb.Padding) == total))
            {
                state.Findings.AddNow(Severity.Warning, "mp4.itunsmpb-total",
                    $"iTunSMPB's encoder delay, samples and padding add up to {Counts.Number(sum)}, but the samples of track {track.Id} last {Counts.Of(total, "unit", "units")} of its timescale.", smpb.Node);
            }

            if (editDelay is { } delay && delay != smpb.Delay)
            {
                state.Findings.AddNow(Severity.Warning, "mp4.gapless-disagree",
                    $"The edit list of track {track.Id} skips {Counts.Of(delay, "sample", "samples")} at the start, but iTunSMPB gives an encoder delay of {Counts.Number(smpb.Delay)}; players that read one or the other play different samples.", smpb.Node);
            }
            else if (editPadding is { } padding && padding != smpb.Padding)
            {
                state.Findings.AddNow(Severity.Warning, "mp4.gapless-disagree",
                    $"The edit list of track {track.Id} leaves {Counts.Of(padding, "sample", "samples")} at the end, but iTunSMPB gives a padding of {Counts.Number(smpb.Padding)}; players that read one or the other play different samples.", smpb.Node);
            }
        }

        if (nodes.Count > 0)
        {
            Node gapless = track.Box.Add(new Node("Gapless", track.Box.Offset, track.Box.Length) { Kind = NodeKind.Statistics, Description = Explain.Gapless, Topic = Topics.GaplessPlayback });
            foreach (Node node in nodes)
            {
                gapless.Add(node);
            }
        }
    }

    // 8.6.6: an empty edit delays the presentation, more than one media edit cuts it into pieces
    // players handle differently, and a rate other than 1 is a dwell or a change of speed.
    private static void CheckEdits(State state, Track track, List<Edit> edits, Node elst)
    {
        string label = $"track {track.Id}";
        int media = edits.Count(e => e.MediaTime >= 0);
        if (edits.Any(e => e.MediaTime == -1))
        {
            state.Findings.AddNow(Severity.Info, "mp4.edit-list-empty-edit", $"The edit list of {label} starts or pauses the presentation with an empty edit.", elst);
        }

        if (media > 1)
        {
            state.Findings.AddNow(Severity.Info, "mp4.edit-list-several-edits", $"The edit list of {label} plays {Counts.Number(media)} stretches of the media; players differ in how they follow more than one.", elst);
        }

        if (edits.Any(e => e.MediaTime < -1))
        {
            state.Findings.AddNow(Severity.Warning, "mp4.edit-list-invalid-time", $"The edit list of {label} has a media time below -1, which ISO/IEC 14496-12 does not define.", elst);
        }

        if (edits.Any(e => e.MediaTime >= 0 && e.Rate != 1))
        {
            state.Findings.AddNow(Severity.Info, "mp4.edit-list-rate", $"The edit list of {label} plays media at a rate other than 1.", elst);
        }

        // The media time where an edit ends: its duration counts at its rate, and a rate of 0 holds one moment and uses up no media (8.6.6.3).
        double MediaEnd(Edit e) => e.MediaTime + (e.SegmentDuration * Math.Max(e.Rate, 0) * track.Timescale / state.MovieTimescale);

        // A fragmented file's mdhd box holds the media before its fragments (often 0): the fragments' samples add their durations (8.8.8).
        // A writer that states the whole presentation in mdhd of a fragmented file makes the sum count its media twice, which only makes the check more lenient.
        // The timeline of the fragments starts at their tfdt, so where it does not start at 0 its end is the larger figure.
        ulong? mediaDuration = state.Fragments > 0 ? FragmentedDuration(track) : track.MediaDuration;
        if (mediaDuration is { } duration && (state.Fragments == 0 || duration > 0) && track.Timescale > 0 && state.MovieTimescale > 0
            && edits.FindIndex(e => e.MediaTime >= 0 && MediaEnd(e) > duration + 1) is var at and >= 0)
        {
            Edit beyond = edits[at];
            // The edit's node where it is listed, else the node that counts the rest.
            Node shown = at < MaxListedEntries ? elst.Children.Where(c => c.Name == "Edit").ElementAt(at) : elst.Children.FirstOrDefault(c => c.Name == "More Entries") ?? elst;
            state.Findings.AddNow(Severity.Warning, "mp4.edit-beyond-media",
                $"An edit of {label} plays media up to {MediaEnd(beyond).ToString("N0", CultureInfo.InvariantCulture)} units, past the media's {Counts.Number(duration)}.", shown);
        }
    }
}
