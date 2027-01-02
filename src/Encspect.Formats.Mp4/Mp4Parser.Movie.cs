using Encspect.Core;

namespace Encspect.Formats.Mp4;

// The boxes that describe the movie and its tracks (ISO/IEC 14496-12 8.2 to 8.7, 8.6.5 and 8.6.6).
public sealed partial class Mp4Parser
{
    // Tables list at most this many entries as nodes; the rest is one node. Every sample still gets
    // its node from the codec that reads it.
    private const int MaxListedEntries = 1000;

    private static bool ParseKnown(State state, Node node, BoxHeader header, BoxFields f, int depth)
    {
        switch (header.Type)
        {
            case "mvhd":
                MovieHeader(state, node, f);
                return true;
            case "tkhd":
                TrackHeader(state, node, f);
                return true;
            case "elng":
                ExtendedLanguage(node, f);
                return true;
            case "kind" when state.ParentType is "udta" or "prsl":
                TrackKind(node, f);
                return true;
            case "labl" when state.ParentType is "udta" or "prsl":
                Label(node, f);
                return true;
            case var _ when state.ParentType == "tref":
                TrackReferences(state, node, f);
                return true;
            case var _ when state.ParentType == "grpl" && f.Remaining >= 12:
                EntityGroup(state, node, header, f, depth);
                return true;
            case "mdhd":
                MediaHeader(state, node, f);
                return true;
            case "hdlr":
                Handler(state, node, f);
                return true;
            case "smhd":
                FullBox(node, f);
                f.Fixed(node, "Balance", 2, 8, Explain.Balance);
                f.U16(node, "Reserved", Explain.Reserved);
                return true;
            case "dref":
                FullBox(node, f);
                f.Count32(node, "Entries", Explain.DataEntries);
                if (state.IsInMediaInformation && state.Track is { DataReferences: null } referring)
                {
                    referring.DataReferences = DataReferences(state, referring, node, f.Position, f.End);
                }

                ReadChildren(state, node, f.Position, f.End, depth + 1);
                return true;
            case "url " or "urn ":
                uint flags = FullBox(node, f).Flags;
                node.Value = (flags & 1) != 0 ? "media data in this file" : "media data elsewhere";
                if (f.Remaining > 0)
                {
                    f.CString(node, header.Type == "urn " ? "Name" : "Location", header.Type == "urn " ? Explain.DataName : Explain.DataLocation);
                }

                if (header.Type == "urn " && f.Remaining > 0)
                {
                    f.CString(node, "Location", Explain.DataLocation);
                }

                return true;
            case "imdt" when state.ParentType == "dref":
                FullBox(node, f);
                node.Value = "media data in an imda box";
                f.U32(node, "Identified Media Data ID", Explain.ImdaReference);
                return true;
            case "snim" when state.ParentType == "dref":
                FullBox(node, f);
                node.Value = "media data in imda boxes";
                return true;
            case "!mov" or "!mof" or "!six" or "!ssx":
                // 8.16.3: the compressed payload of the box this one replaces, without its header.
                if (header.Type == "!mov" && depth == 0)
                {
                    state.CompressedMovie ??= node;
                }
                else if (header.Type == "!mof" && depth == 0)
                {
                    state.Findings.Add(Severity.Info, "mp4.fragment-compressed", node, times => times == 1
                        ? $"The movie fragment at 0x{node.Offset:X} is compressed (!mof, ISO/IEC 14496-12 8.16.7), which Encspect does not decompress, so its samples are not read."
                        : $"{Counts.Number(times)} movie fragments are compressed (!mof, ISO/IEC 14496-12 8.16.7), first at 0x{node.Offset:X}; Encspect does not decompress them, so their samples are not read.");
                }

                if (f.Remaining > 0)
                {
                    node.Add(new Node("Compressed Data", f.Position, f.Remaining, NodeValue.Integer(f.Remaining, "bytes")) { Description = Explain.CompressedData });
                }

                return true;
            case "imda":
                uint identifier = f.U32(node, "Identified Media Data ID", Explain.ImdaIdentifier);
                if (depth == 0)
                {
                    if (!state.ImdaIdentifiers.Add(identifier))
                    {
                        state.Findings.Add(Severity.Warning, "mp4.imda-identifier-repeated", node,
                            boxes => $"The imda box at 0x{node.Offset:X} has the identifier {identifier} of one before it, where ISO/IEC 14496-12 8.1.4.3 asks for different ones{(boxes > 1 ? $"; {Counts.Number(boxes)} boxes do so" : "")}; the first is read.");
                    }

                    // 8.1.4: an imda box holds media data as an mdat box does, so samples may lie in it.
                    state.Mdats.Add((f.Position, f.End, node));
                }

                if (f.Remaining > 0)
                {
                    node.Add(new Node("Data", f.Position, f.Remaining, NodeValue.Integer(f.Remaining, "bytes")) { Description = Explain.MediaData });
                }

                return true;
            case "elst":
                EditList(state, node, f);
                return true;
            case "stsd":
                SampleDescription(state, node, header, f, depth);
                return true;
            case "esds":
                ElementaryStreamDescriptor(state, node, f);
                return true;
            case "sbtd":
                SourceBitDepth(state, node, f);
                return true;
            case "dac3" or "dec3" or "ddts" or "dmlp":
                CodecSpecificBox(state, node, f);
                return true;
            case "dfLa" when state.CurrentEntry is not null:
                FlacSpecificBox(state, node, f);
                return true;
            case "pcmC" when state.CurrentEntry is not null:
                PcmConfigurationBox(state, node, f);
                return true;
            case "enda" when state.CurrentEntry is not null:
                Endianness(state, node, f);
                return true;
            case "dOps" when state.CurrentEntry is not null:
                OpusSpecificBox(state, node, f);
                return true;
            case "alac" when state.CurrentEntry is not null:
                AlacSpecificBox(state, node, f);
                return true;
            case "btrt":
                f.U32(node, "Buffer Size", Explain.BtrtBufferSize, unit: "bytes");
                f.U32(node, "Maximum Bitrate", Explain.BtrtMaxBitrate, unit: "bit/s");
                f.U32(node, "Average Bitrate", Explain.BtrtAverageBitrate, unit: "bit/s");
                return true;
            case "chan":
                QuickTimeChannelLayout(state, node, f);
                return true;
            case "chnl":
                IsoChannelLayout(state, node, f);
                return true;
            case "dmix" when state.CurrentEntry is not null && !state.InSinf:
                DownmixInstructions(state, node, f);
                return true;
            case "frma":
                OriginalFormat(state, node, f);
                return true;
            case "schm":
                SchemeType(state, node, f);
                return true;
            case "tenc":
                TrackEncryption(state, node, f);
                return true;
            case "pssh":
                ProtectionSystemSpecificHeader(state, node, f);
                return true;
            case "senc":
                SampleEncryption(state, node, f);
                return true;
            case "srat" when state.CurrentEntry is not null && !state.InSinf:
                SamplingRate(state, node, f);
                return true;
            case "saiz":
                SampleAuxiliaryInformationSizes(state, node, f);
                return true;
            case "saio":
                SampleAuxiliaryInformationOffsets(state, node, f);
                return true;
            case "adrm" when state.CurrentEntry is { Format: "aavd" }:
                AudibleDrm(state, node, f);
                return true;
            case "user" or "key " or "iviv" or "priv" when state.InSinf:
                return ItunesProtectionBox(state, node, f);
            case "stts":
                TimeToSample(state, node, f);
                return true;
            case "ctts":
                CompositionOffsets(state, node, f);
                return true;
            case "stsc":
                SampleToChunk(state, node, f);
                return true;
            case "stsz":
                SampleSizes(state, node, f);
                return true;
            case "stz2":
                CompactSampleSizes(state, node, f);
                return true;
            case "stco" or "co64":
                ChunkOffsets(state, node, f, header.Type == "co64" ? 8 : 4);
                return true;
            case "stss":
                SyncSamples(state, node, f);
                return true;
            case "sgpd":
                SampleGroupDescription(state, node, f);
                return true;
            case "sbgp":
                SampleToGroup(state, node, f);
                return true;
            case "csgp":
                CompactSampleToGroup(state, node, f);
                return true;
            case "meta":
                Meta(state, node, header, f, depth);
                return true;
            case "keys":
                Keys(state, node, f);
                return true;
            case "ilst":
                ItemList(state, node, header, f, depth);
                return true;
            case "ID32":
                Id32(state, node, f);
                return true;
            case "tlou" or "alou" when state.ParentType == "ludt":
                LoudnessBox(state, node, header, f);
                return true;
            case "chpl":
                NeroChapters(state, node, f);
                return true;
            case "tags" when IsNeroTags(state, header):
                NeroTags(state, node, header, f, depth);
                return true;
            case "mehd" or "trex" or "mfhd" or "tfhd" or "tfdt" or "trun" or "sidx" or "tfra" or "mfro":
                FragmentBox(state, node, header, f);
                return true;
            default:
                if (header.Type.StartsWith('©') && state.ParentType == "udta")
                {
                    return QuickTimeText(state, node, header, f);
                }

                return false;
        }
    }

    // A box afconvert's M4A files carry in the audio sample entry: four bytes that are zero in every file seen, then the
    // bit depth of the source as text ("I16": 16-bit integers), which afinfo prints as "source bit depth". Not in ISO/IEC
    // 14496-12 or 14496-14, so it is read as the files show it (macOS 15, afconvert).
    private static void SourceBitDepth(State state, Node node, BoxFields f)
    {
        FullBox(node, f);
        if (f.Remaining > 0 && f.Remaining <= 16)
        {
            node.Value = Latin1OrUtf8(f.Bytes(node, "Source Bit Depth", f.Remaining, Explain.SourceBitDepth, b => Latin1OrUtf8(b)));
        }

        if (state.CurrentEntry is { } entry)
        {
            entry.SourceBitDepthNode ??= node;
        }
    }

    // ETSI TS 102 366 F.4 and F.6: AC-3's and E-AC-3's configuration, which the codec parser reads
    // field by field (as the AudioSpecificConfig of an esds box).
    private static void CodecSpecificBox(State state, Node node, BoxFields f)
    {
        long start = f.Position;
        byte[] data = f.TakeBytes(f.Remaining);
        node.Value = NodeValue.Integer(data.Length, "bytes");
        if (state.CurrentEntry is { DecoderSpecificInfo: null } entry)
        {
            entry.DecoderSpecificInfo = new MappedBytes(data, start);
            entry.DecoderSpecificInfoNode = node;
        }
        else if (data.Length > 0)
        {
            node.Add(new Node("Data", start, data.Length, NodeValue.Integer(data.Length, "bytes")) { Description = Explain.UnreadData });
        }
    }

    // The FLAC specific box of an fLaC sample entry (Xiph.org's encapsulation of FLAC in ISO base media files): version and flags, then the FLAC stream's metadata blocks as
    // the FLAC format lays them out, STREAMINFO first, the last with the last-block flag. The codec parser reads the blocks, as it reads those of Matroska's CodecPrivate.
    private static void FlacSpecificBox(State state, Node node, BoxFields f)
    {
        FullBox(node, f);
        long start = f.Position;
        byte[] data = f.TakeBytes(f.Remaining);
        node.Value = NodeValue.Integer(data.Length, "bytes");
        if (state.CurrentEntry is { DecoderSpecificInfo: null } entry && data.Length > 0)
        {
            entry.DecoderSpecificInfo = new MappedBytes(data, start);
            entry.DecoderSpecificInfoNode = node;
        }
        else if (data.Length > 0)
        {
            node.Add(new Node("Data", start, data.Length, NodeValue.Integer(data.Length, "bytes")) { Description = Explain.UnreadData });
        }
    }

    // The PCM configuration box of an ipcm or fpcm sample entry (ISO/IEC 23003-5): version and flags, the format flags (bit 0 is set for little-endian samples) and the
    // bits of a sample.
    private static void PcmConfigurationBox(State state, Node node, BoxFields f)
    {
        FullBox(node, f);
        if (f.Remaining < 2)
        {
            return;
        }

        long flagsAt = f.Position;
        byte flags = f.U8(node, "Format Flags", Explain.PcmFormatFlags);
        node.Children[^1].Add(Node.FromBits("IsLittleEndian", flagsAt, 7, 8, NodeValue.Boolean((flags & 1) != 0), description: Explain.PcmIsLittleEndian));
        byte bits = f.U8(node, "Sample Size", Explain.PcmSampleSize, unit: "bits");
        if (state.CurrentEntry is { PcmConfiguration: null } entry)
        {
            entry.PcmConfiguration = ((flags & 1) != 0, bits);
        }
    }

    // QuickTime's endianness box, in the wave box of a sound sample description version 1: 0 for big-endian samples, 1 for little-endian (QuickTime File Format, Sound sample
    // description extensions).
    private static void Endianness(State state, Node node, BoxFields f)
    {
        if (f.Remaining < 2)
        {
            return;
        }

        ushort value = f.U16(node, "IsLittleEndian", Explain.Enda);
        node.Children[^1].Value = NodeValue.Boolean(value != 0);
        node.Value = value != 0 ? "little-endian" : "big-endian";
        if (state.CurrentEntry is { IsLittleEndianByEnda: null } entry)
        {
            entry.IsLittleEndianByEnda = value != 0;
        }
    }

    // The Opus specific box of an Opus sample entry (the Opus in ISO base media file format encapsulation, Xiph.Org's "Encapsulation of Opus in ISO Base Media File Format" 4.3.2):
    // the identification header's fields of RFC 7845 section 5.1, big-endian and without the magic. The codec parser reads them as the identification header, which is
    // put together from them (the same bytes an Ogg stream or Matroska's CodecPrivate holds).
    private static void OpusSpecificBox(State state, Node node, BoxFields f)
    {
        long start = f.Position;
        byte[] raw = f.TakeBytes(f.Remaining);
        node.Value = NodeValue.Integer(raw.Length, "bytes");
        if (raw.Length < 11 || raw[1] == 0)
        {
            return;
        }

        if (raw[0] != 0)
        {
            state.Findings.AddNow(Severity.Warning, "mp4.opus-version",
                $"The Opus specific box has version {raw[0]}, where the encapsulation defines version 0 and says a reader must not read another; its fields are not read, so the track is not analyzed.", node);
            return;
        }

        int channels = raw[1];
        int family = raw[10];
        if (family != 0 && raw.Length < 13 + channels)
        {
            return;
        }

        // The identification header, field by field as RFC 7845 section 5.1 lays it out (little-endian, with the magic), from the box's big-endian fields.
        byte[] head = new byte[family == 0 ? 19 : 21 + channels];
        "OpusHead"u8.CopyTo(head);
        head[8] = 1;
        head[9] = (byte)channels;
        head[10] = raw[3];
        head[11] = raw[2];
        head[12] = raw[7];
        head[13] = raw[6];
        head[14] = raw[5];
        head[15] = raw[4];
        head[16] = raw[9];
        head[17] = raw[8];
        head[18] = (byte)family;
        if (family != 0)
        {
            raw.AsSpan(11, 2 + channels).CopyTo(head.AsSpan(19));
        }

        if (state.CurrentEntry is { DecoderSpecificInfo: null } entry)
        {
            entry.DecoderSpecificInfo = MappedBytes.Opaque(head, start, start + raw.Length);
            entry.DecoderSpecificInfoNode = node;
        }
    }

    // Apple's ALAC magic cookie box in an alac sample entry (ALACMagicCookieDescription.txt): version and flags, then the cookie, which the codec parser
    // reads field by field.
    private static void AlacSpecificBox(State state, Node node, BoxFields f)
    {
        FullBox(node, f);
        long start = f.Position;
        byte[] data = f.TakeBytes(f.Remaining);
        node.Value = NodeValue.Integer(data.Length, "bytes");
        if (state.CurrentEntry is { DecoderSpecificInfo: null } entry && data.Length > 0)
        {
            entry.DecoderSpecificInfo = new MappedBytes(data, start);
            entry.DecoderSpecificInfoNode = node;
        }
        else if (data.Length > 0)
        {
            node.Add(new Node("Data", start, data.Length, NodeValue.Integer(data.Length, "bytes")) { Description = Explain.UnreadData });
        }
    }

    // ISO/IEC 14496-12 4.2: version and flags open a full box.
    private static (int Version, uint Flags) FullBox(Node node, BoxFields f)
    {
        int version = f.U8(node, "Version", Explain.Version);
        uint flags = (uint)f.Field(node, "Flags", 3, Explain.Flags, v => NodeValue.Hex((long)v, 6));
        return (version, flags);
    }

    // ISO/IEC 14496-12 4.2.2 has a reader skip a full box of a version it does not know; these boxes are read as version 0 instead, and say so.
    private static int ReadAsVersion0Or1(State state, Node node, string type, int version)
    {
        if (version > 1)
        {
            state.Findings.Add(Severity.Info, "mp4.box-version-unknown", node, times => times == 1
                ? $"The {type} box at 0x{node.Offset:X} has version {version}, which ISO/IEC 14496-12 does not define; it is read as version 0."
                : $"{Counts.Number(times)} boxes have versions that ISO/IEC 14496-12 does not define, first the {type} box at 0x{node.Offset:X} with version {version}; they are read as version 0.");
        }

        return version;
    }

    // 8.2.2.
    private static void MovieHeader(State state, Node node, BoxFields f)
    {
        int size = ReadAsVersion0Or1(state, node, "mvhd", FullBox(node, f).Version) == 1 ? 8 : 4;
        f.Time(node, "Creation Time", size, Explain.CreationTime);
        f.Time(node, "Modification Time", size, Explain.ModificationTime);
        uint timescale = f.U32(node, "Timescale", Explain.MovieTimescale, unit: "units per second");
        ulong duration = f.Duration(node, "Duration", size, timescale, Explain.MovieDuration);
        f.Fixed(node, "Rate", 4, 16, Explain.Rate);
        f.Fixed(node, "Volume", 2, 8, Explain.MovieVolume);
        f.Skip(10);
        f.Bytes(node, "Matrix", 36, Explain.Matrix);
        f.Skip(24);
        f.U32(node, "Next Track ID", Explain.NextTrackId);
        // A moov box that is not the movie sets nothing of it.
        if (state.MovieHeader is null && !state.IsMovieIgnored)
        {
            state.MovieTimescale = timescale;
            state.MovieDuration = duration;
            state.MovieHeader = node;
        }
    }

    // 12.2.3: the actual sampling rate, which the sample entry's 16.16 field may only be a multiple or fraction of.
    private static void SamplingRate(State state, Node node, BoxFields f)
    {
        FullBox(node, f);
        uint rate = f.U32(node, "Sampling Rate", Explain.SamplingRate, unit: "Hz");
        node.Value = NodeValue.Integer(rate, "Hz");
        if (rate == 0)
        {
            state.Findings.Add(Severity.Warning, "mp4.sampling-rate-zero", node, times => times == 1
                ? $"The srat box at 0x{node.Offset:X} states a sampling rate of 0 Hz, so the sample entry's own rate is used."
                : $"{Counts.Number(times)} srat boxes state a sampling rate of 0 Hz, first at 0x{node.Offset:X}; the sample entries' own rates are used.");
        }

        if (state.CurrentEntry is { } entry && rate > 0)
        {
            entry.SampleRate = rate;
            entry.HasSamplingRateBox = true;
        }
    }

    // 8.7.2: where each entry of a track's dref box says the media data is, in the entries' order, from 1: this file (flag 1, and any type the analyzer does not
    // know), another file (url or urn without that flag) or an imda box (imdt and snim), whose offsets count from the box's payload.
    private static List<DataPlace> DataReferences(State state, Track track, Node dref, long position, long end)
    {
        var places = new List<DataPlace>();
        while (position < end && places.Count < ushort.MaxValue && ReadHeader(state.Reader, position, end) is { } header && header.End > position)
        {
            state.Context.CancellationToken.ThrowIfCancellationRequested();
            var fields = new BoxFields(state.Reader, header.PayloadStart, Math.Min(header.End, end));
            DataPlace place = header.Type switch
            {
                "imdt" => DataPlace.ImdaById,
                "snim" => DataPlace.ImdaByFragment,
                "url " or "urn " when fields.Remaining >= 4 && (fields.Take(4) & 1) == 0 => DataPlace.OtherFile,
                _ => DataPlace.ThisFile,
            };

            // 8.7.2.3: a url entry without the flag holds its location and a urn entry its name, with or without a location; one with neither names no other file.
            if (place == DataPlace.OtherFile && (fields.Remaining == 0 || (fields.Take(1) == 0 && (header.Type == "url " || fields.Remaining == 0 || fields.Take(1) == 0))))
            {
                place = DataPlace.ThisFile;
                int number = places.Count + 1;
                string lacking = header.Type == "url " ? "location" : "name";
                state.Findings.Add(Severity.Warning, "mp4.data-reference-no-location", dref, times => times == 1
                    ? $"Data reference {number} of the dref box at 0x{dref.Offset:X} is a {header.Type.TrimEnd()} entry with neither the same-file flag nor a {lacking}, which ISO/IEC 14496-12 8.7.2.3 requires; it is read as this file."
                    : $"{Counts.Number(times)} url or urn entries have neither the same-file flag nor what names the data (a location, a name), which ISO/IEC 14496-12 8.7.2.3 requires, first data reference {number} of the dref box at 0x{dref.Offset:X}; they are read as this file.");
            }

            places.Add(place);
            if (place == DataPlace.ImdaById && header.PayloadStart + 8 <= Math.Min(header.End, end))
            {
                var identifier = new BoxFields(state.Reader, header.PayloadStart + 4, Math.Min(header.End, end));
                track.ImdaReferences[places.Count] = (uint)identifier.Take(4);
            }

            position = header.End;
        }

        return places;
    }

    // 8.3.2.
    private static void TrackHeader(State state, Node node, BoxFields f)
    {
        (int version, uint flags) = FullBox(node, f);
        int size = ReadAsVersion0Or1(state, node, "tkhd", version) == 1 ? 8 : 4;
        node.Add(Node.FromBits("IsEnabled", node.Children[^1].Offset + 2, 7, 8, NodeValue.Boolean((flags & 1) != 0), description: Explain.IsEnabled));
        f.Time(node, "Creation Time", size, Explain.CreationTime);
        f.Time(node, "Modification Time", size, Explain.ModificationTime);
        uint id = f.U32(node, "Track ID", Explain.TrackId);
        f.Skip(4);
        ulong duration = f.Duration(node, "Duration", size, state.MovieTimescale, Explain.TrackDuration);
        f.Skip(8);
        // 8.3.2.2: both are signed.
        f.Field(node, "Layer", 2, Explain.Layer, v => NodeValue.Integer((short)(ushort)v));
        f.Field(node, "Alternate Group", 2, Explain.AlternateGroup, v => NodeValue.Integer((short)(ushort)v));
        f.Fixed(node, "Volume", 2, 8, Explain.TrackVolume);
        f.Skip(2);
        f.Bytes(node, "Matrix", 36, Explain.Matrix);
        f.Fixed(node, "Width", 4, 16, Explain.Width);
        f.Fixed(node, "Height", 4, 16, Explain.Height);
        if (state.Track is { TrackHeader: null } track)
        {
            track.Id = id;
            state.TracksById.TryAdd(id, track);
            state.TrackIdCounts[id] = state.TrackIdCounts.GetValueOrDefault(id) + 1;
            track.TrackDuration = duration;
            track.TrackHeader = node;
            node.Value = $"Track Header, track {id}";
        }
    }

    // 8.4.2: the media's timescale and duration, and its language as three letters packed into
    // 5 bits each, offset by 0x60 (ISO 639-2/T).
    private static void MediaHeader(State state, Node node, BoxFields f)
    {
        int size = ReadAsVersion0Or1(state, node, "mdhd", FullBox(node, f).Version) == 1 ? 8 : 4;
        f.Time(node, "Creation Time", size, Explain.CreationTime);
        f.Time(node, "Modification Time", size, Explain.ModificationTime);
        uint timescale = f.U32(node, "Timescale", Explain.MediaTimescale, unit: "units per second");
        ulong duration = f.Duration(node, "Duration", size, timescale, Explain.MediaDuration);
        // QuickTime takes a value below 0x400 for a Macintosh language code (0 is English).
        f.Field(node, "Language", 2, Explain.Language, v => v < 0x400 ? $"{v} (Macintosh language code)"
            : new string([(char)(((v >> 10) & 0x1F) + 0x60), (char)(((v >> 5) & 0x1F) + 0x60), (char)((v & 0x1F) + 0x60)]));
        f.U16(node, "Quality", Explain.Quality);
        if (state.Track is { MediaHeader: null } track)
        {
            track.Timescale = timescale;
            track.MediaDuration = duration;
            track.MediaHeader = node;
        }
    }

    // 8.4.3: QuickTime puts a component type where ISO/IEC 14496-12 has pre_defined, and a Pascal
    // string where it has a null-terminated name.
    private static void Handler(State state, Node node, BoxFields f)
    {
        FullBox(node, f);
        string component = f.FourCc(node, "Component Type", Explain.ComponentType);
        string handler = f.FourCc(node, "Handler Type", Explain.HandlerType);
        f.Skip(Math.Min(12, f.Remaining));
        if (f.Remaining > 0)
        {
            long at = f.Position;
            byte first = (byte)f.Take(1);
            if (component == "mhlr" || component == "dhlr" || (first == f.Remaining && first > 0))
            {
                byte[] name = f.TakeBytes(Math.Min(first, f.Remaining));
                node.Add(new Node("Name", at, 1 + name.Length, Latin1OrUtf8(name)) { Description = Explain.HandlerName });
            }
            else
            {
                var rest = new BoxFields(f.Reader, at, f.End);
                rest.CString(node, "Name", Explain.HandlerName);
            }
        }

        node.Value = $"{handler} ({HandlerName(handler)})";
        // The track's handler is the media's (8.4.3): that of the hdlr box in mdia, not the metadata handler of a meta box in the trak box.
        if (node.Children.Count > 0 && state.ParentType == "mdia" && state.Track is { Handler: null } track && component != "dhlr")
        {
            track.Handler = handler;
        }

        state.MetaHandler = handler;
    }

    private static string HandlerName(string handler) => handler switch
    {
        "soun" => "sound",
        "vide" => "video",
        "hint" => "hint",
        "meta" => "timed metadata",
        "text" or "sbtl" or "subt" => "text",
        "mdir" => "iTunes metadata",
        "mdta" => "QuickTime metadata",
        "ID32" => "ID3v2 metadata",
        "alis" => "alias data",
        "url " => "URL data",
        _ => "other",
    };

    // 8.6.6: each edit maps a stretch of the presentation (in the movie's timescale) to the media
    // (in the media's timescale) from media_time on; -1 is an empty edit, a pause.
    private static void EditList(State state, Node node, BoxFields f)
    {
        (int version, uint flags) = FullBox(node, f);
        int size = ReadAsVersion0Or1(state, node, "elst", version) == 1 ? 8 : 4;
        uint count = f.Count32(node, "Entries", Explain.EditEntries);
        var edits = new List<Edit>();
        for (uint i = 0; i < count; i++)
        {
            if (i % 4096 == 0)
            {
                state.Context.CancellationToken.ThrowIfCancellationRequested();
            }

            long start = f.Position;
            if (i >= MaxListedEntries)
            {
                // Past the entries shown, the edits are read for the checks and the duration without nodes.
                ulong pastDuration = f.Take(size);
                long pastTime = size == 8 ? (long)f.Take(8) : (int)(uint)f.Take(4);
                edits.Add(new Edit(pastDuration, pastTime, (int)(uint)f.Take(4) / 65536.0));
                continue;
            }

            var edit = new Node("Edit", start, (2 * size) + 4) { Description = Explain.Edit };
            ulong duration = f.Duration(edit, "Segment Duration", size, state.MovieTimescale, Explain.SegmentDuration);
            long mediaTime = size == 8 ? (long)f.Take(8) : (int)(uint)f.Take(4);
            NodeValue shown = mediaTime switch
            {
                -1 => "-1 (empty edit)",
                < 0 => $"{mediaTime} (invalid)",
                _ => NodeValue.Integer(mediaTime, "units of the media's timescale", "unit of the media's timescale"),
            };
            edit.Add(new Node("Media Time", start + size, size, shown) { Description = Explain.MediaTime });
            double rate = f.Fixed(edit, "Media Rate", 4, 16, Explain.MediaRate);
            node.Add(edit);
            edits.Add(new Edit(duration, mediaTime, rate));
        }

        if (count > MaxListedEntries)
        {
            node.Add(new Node("More Entries", node.Children[^1].End, f.Position - node.Children[^1].End, NodeValue.Integer(count - MaxListedEntries, "entries", "entry")) { Description = Explain.MoreEntries });
        }

        if (state.Track is { Edits: null } track)
        {
            // 8.6.6.3: with RepeatEdits the list runs again and again for the track's whole duration.
            track.IsEditListRepeated = (flags & 1) != 0;
            track.Edits = edits;
            track.EditListNode = node;
        }
    }
}
