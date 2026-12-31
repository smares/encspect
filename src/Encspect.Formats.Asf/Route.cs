using Encspect.Core;

namespace Encspect.Formats.Asf;

public sealed partial class AsfParser
{
    // The checks that need the whole header and the packets: what the specification requires of the
    // file as a whole (sections 2.3, 3.1, 3.2, 8.2).
    private static void Check(State state)
    {
        FindingCollector findings = state.Findings;
        state.FlushUnknownObjects();
        Node file = state.File;
        Node anchor = state.HeaderNode ?? file;

        foreach (ExtensionRecord record in state.ExtensionRecords)
        {
            if (state.Stream(record.Number) is { } stream)
            {
                stream.Extension = record.Node;
                stream.DataBitrate = record.DataBitrate;
            }
            else
            {
                findings.AddNow(Severity.Warning, "asf.extended-stream-unknown",
                    $"The Extended Stream Properties Object at 0x{record.Node.Offset:X} extends stream {record.Number}, which no Stream Properties Object describes.", record.Node);
            }
        }

        foreach ((int number, uint bitrate, Node node) in state.PendingBitrates)
        {
            if (state.Stream(number) is { } stream)
            {
                stream.AverageBitrate = bitrate;
            }
            else
            {
                findings.AddNow(Severity.Warning, "asf.bitrate-record-unknown", $"The Stream Bitrate Properties Object has a record for stream {number}, which no Stream Properties Object describes.", node);
            }
        }

        if (state.HeaderNode is null)
        {
            return;
        }

        if (state.FilePropertiesNode is null)
        {
            findings.AddNow(Severity.Warning, "asf.missing-file-properties", "The Header Object holds no File Properties Object, which the specification requires (section 2.3).", state.HeaderNode);
        }

        if (state.HeaderExtensionCount == 0)
        {
            findings.AddNow(Severity.Warning, "asf.missing-header-extension", "The Header Object holds no Header Extension Object, which the specification requires (section 2.3).", state.HeaderNode);
        }
        else if (state.HeaderExtensionCount > 1)
        {
            findings.AddNow(Severity.Warning, "asf.duplicate-header-extension", "The Header Object holds more than one Header Extension Object; the specification allows one (section 3.4).", state.HeaderNode);
        }

        if (state.StreamPropertiesCount == 0)
        {
            findings.AddNow(Severity.Warning, "asf.no-streams", "The Header Object holds no Stream Properties Object, which the specification requires (section 2.3).", state.HeaderNode);
        }

        if (state.DataNode is null)
        {
            findings.AddNow(Severity.Warning, "asf.missing-data", "The file holds no Data Object, which the specification requires (section 2.2).", file);
        }

        if (state.FilePropertiesNode is not null)
        {
            if (state.IsBroadcast)
            {
                findings.AddNow(Severity.Info, "asf.broadcast", "The File Properties Object sets the broadcast flag: the file is being created, and its file size, packet count and durations are invalid (section 3.2).", state.FilePropertiesNode);
            }
            else if (state.FileSize != (ulong)state.Reader.Length)
            {
                findings.AddNow(Severity.Warning, "asf.file-size",
                    $"The File Properties Object gives the file size as {Counts.Of(state.FileSize, "byte", "bytes")}, but the file holds {Counts.Number(state.Reader.Length)}.", state.FileSizeNode!);
            }

            if (state.MinPacketSize != state.MaxPacketSize)
            {
                findings.AddNow(Severity.Warning, "asf.packet-size",
                    $"The File Properties Object gives different minimum ({Counts.Number(state.MinPacketSize)}) and maximum ({Counts.Number(state.MaxPacketSize)}) packet sizes; the specification makes them equal, and fixed-size packets are required (sections 3.2 and 8.2.13).", state.PacketSizeNode!);
            }
            else if (state.MaxPacketSize > 65535)
            {
                findings.AddNow(Severity.Warning, "asf.packet-size", $"The packet size is {Counts.Of(state.MaxPacketSize, "byte", "bytes")}; the specification asks for less than 64 KB (section 8.2.14).", state.PacketSizeNode!);
            }
        }

        if (state.IndexParametersNode is not null && state.IndexObjects == 0)
        {
            findings.AddNow(Severity.Warning, "asf.index-missing", "The header holds an Index Parameters Object, but the file holds no Index Object.", state.IndexParametersNode);
        }

        if (state.Figures is { } figures)
        {
            foreach ((int number, StreamFigures stream) in figures.Streams.OrderBy(s => s.Key))
            {
                if (state.Stream(number) is null)
                {
                    findings.AddNow(Severity.Info, "asf.payload-unknown-stream",
                        $"{Plural(stream.Payloads, "payload", "payloads")} belong to stream {number}, which no Stream Properties Object describes; readers ignore them (section 8.2.7).", state.DataNode!, 1);
                }
            }

            foreach (StreamEntry stream in state.Streams)
            {
                if (!figures.Streams.ContainsKey(stream.Number) && figures.PacketCount > 0)
                {
                    findings.AddNow(Severity.Info, "asf.stream-without-payloads", $"Stream {stream.Number} has a Stream Properties Object, but no payload belongs to it.", stream.Properties!);
                }
            }
        }
    }

    // Hands each audio stream's media objects to the codec parser of its format tag (the routes of
    // the host): "wma" for Windows Media Audio versions 1 and 2, "wma-pro", "wma-lossless" and
    // "wma-voice". A codec without a parser, an encrypted stream and spread audio, whose payloads are
    // scrambled, are findings.
    private static void Route(State state)
    {
        CheckEncryptedStreams(state);
        SummarizeAdvancedEncryption(state);
        StatedIndex? stated = IndexStated(state);
        if (state.DataNode is null || state.Figures is null)
        {
            // Without a Data Object there is nothing to read, but a protected stream is still reported as such.
            foreach (StreamEntry stream in state.Streams)
            {
                int before = state.Context.Streams.Count;
                AddProtectedStream(state, stream);
                if (stated is not null && stream.IsAudio)
                {
                    AttachStated(state, stream, stated, before);
                }
            }

            return;
        }

        AddWriterEvidence(state);
        foreach (StreamEntry stream in state.Streams)
        {
            int before = state.Context.Streams.Count;
            RouteStream(state, stream);
            if (stated is not null && stream.IsAudio)
            {
                AttachStated(state, stream, stated, before);
            }
        }
    }

    private static void RouteStream(State state, StreamEntry stream)
    {
        Node anchor = stream.Properties ?? state.DataNode!;
        if (!stream.IsAudio)
        {
            state.Findings.AddNow(Severity.Info, "asf.stream-not-analyzed", $"Stream {stream.Number} is a {stream.TypeName.ToLowerInvariant()} stream, which is not analyzed; the file's packets are reported as they are.", anchor);
            AddProtectedStream(state, stream);
            return;
        }

        if (stream.Format is not { } format)
        {
            state.Findings.AddNow(Severity.Info, "asf.stream-not-analyzed", $"Stream {stream.Number} is an audio stream without a readable WAVEFORMATEX, so its coding is not analyzed.", anchor);
            AddProtectedStream(state, stream);
            return;
        }

        string? codec = state.Routes.GetValueOrDefault(format.EffectiveTag);
        if (codec is null)
        {
            state.Findings.AddNow(Severity.Info, "asf.codec-not-analyzed",
                $"Stream {stream.Number} is coded as {CodecNameOf(format.EffectiveTag)} (format tag 0x{format.EffectiveTag:X4}), which ASF does not route to a codec parser; its media objects are not analyzed.", anchor);
            AddProtectedStream(state, stream);
            return;
        }

        if (ProtectionOf(state, stream) is { } protection)
        {
            RouteEncrypted(state, stream, codec, format, protection, anchor);
            return;
        }

        PcmCoding? pcm = null;
        if (codec == WaveFormatRoutes.PcmSamples)
        {
            pcm = WaveFormatRoutes.PcmCodingOf(format.EffectiveTag, format.Channels, format.BitsPerSample, format.BlockAlign, format.SamplesPerSecond, false,
                WaveFormatRoutes.StreamLayout(format.Channels, format.Tag == WaveFormatRoutes.Extensible, format.ChannelMask), out string why);
            if (pcm is null)
            {
                state.Findings.AddNow(Severity.Warning, "asf.codec-not-analyzed",
                    $"Stream {stream.Number} is coded as {CodecNameOf(format.EffectiveTag)} (format tag 0x{format.EffectiveTag:X4}) and its WAVEFORMATEX {why}, so its samples are not read; the stream is reported from the header.", anchor);
                AddHeaderStream(state, stream, "samples not read", Explain.UnreadableStream, null, null);
                return;
            }
        }

        if (stream.Spread is { Scrambles: true })
        {
            state.Findings.AddNow(Severity.Info, "asf.audio-spread",
                $"Stream {stream.Number} spreads its audio over {Counts.Of(stream.Spread.Span, "packet", "packets")} (section 9.1.1), which scrambles the media objects; descrambling is not done, so the stream is not analyzed.", anchor);
            return;
        }

        CodecConfiguration? configuration = ConfigurationOf(state, stream, format);
        if (configuration is null)
        {
            state.Findings.AddNow(Severity.Info, "asf.stream-not-analyzed", $"Stream {stream.Number}'s codec-specific data cannot be read.", anchor);
            return;
        }

        if (pcm is not null)
        {
            // The samples are counted from the bytes the media objects hold (not the payloads': a compressed payload's length bytes, the fragments past an object's size and the
            // dropped ones are no samples), which takes one walk over them; it makes the findings about damaged objects, so they do not wait for a decoder.
            long held = 0;
            foreach (MappedBytes mediaObject in MediaObjects(state, stream.Number))
            {
                held += mediaObject.Length;
            }

            configuration = configuration with { Pcm = pcm, DataBytes = held };
        }

        IEnumerable<MappedBytes> objects = MediaObjects(state, stream.Number, report: pcm is null);
        if (codec == "mpeg-audio")
        {
            // The MPEG audio parser reads the packets again from the file, a media object fragmented across packets as the pieces of it.
            configuration = configuration with { Source = state.Reader };
        }

        configuration = configuration with { IsAudioMissingAtEnd = state.IsEndMissing };
        int streamsBefore = state.Context.Streams.Count;
        Node parent = state.DataNode!;
        if (pcm is not null)
        {
            // The PCM parser describes the stream under the node it is handed, which is the stream's own, as the Data Object may hold several.
            long figuresObjects = state.Figures!.Streams.GetValueOrDefault(stream.Number)?.Objects ?? 0;
            parent = state.DataNode!.Add(new Node($"Stream {stream.Number} Media Objects", state.DataNode.Offset, state.DataNode.Length, NodeValue.Integer(figuresObjects, "media objects", "media object"))
            {
                Description = Explain.PcmMediaObjects,
                Topic = Topics.PcmSamples,
            });
        }

        bool routed = state.Context.ParsePackets(codec, parent, objects, configuration);
        if (!routed)
        {
            state.Findings.AddNow(Severity.Info, "asf.codec-not-analyzed",
                $"Stream {stream.Number} is coded as {CodecNameOf(format.EffectiveTag)}, but the analyzer has no parser for the {codec} coding.", anchor);
        }
        else if (codec is "mpeg-audio" or "ac-3")
        {
            CompareStreams(state, stream, format, streamsBefore, anchor);
        }
    }

    // What the stream's WAVEFORMATEX states against what the codec parser found in the frames: the sample rate and the channels.
    private static void CompareStreams(State state, StreamEntry entry, WaveFormat format, int streamsBefore, Node anchor)
    {
        var groups = new HashSet<int>();
        for (int i = streamsBefore; i < state.Context.Streams.Count; i++)
        {
            StreamInfo stream = state.Context.Streams[i];

            // The WAVEFORMATEX states the stream's main audio: the first of those that play together, not the ones beside it (multilingual channels, E-AC-3's further programs).
            if (stream.PlaybackGroup is { } group && !groups.Add(group))
            {
                continue;
            }

            if (stream.SampleRate != 0 && format.SamplesPerSecond != 0 && stream.SampleRate != format.SamplesPerSecond && stream.CoreSampleRate != format.SamplesPerSecond)
            {
                state.Findings.AddNow(Severity.Warning, "asf.sample-rate-differs",
                    $"Stream {entry.Number} states a sampling rate of {Counts.Number(format.SamplesPerSecond)} Hz in its WAVEFORMATEX, but its {stream.Codec} frames are coded at {Counts.Number(stream.SampleRate)} Hz.", anchor);
            }

            if (stream.Channels != 0 && format.Channels != 0 && stream.Channels != format.Channels && stream.CoreChannels != format.Channels)
            {
                state.Findings.AddNow(Severity.Warning, "asf.channels-differ",
                    $"Stream {entry.Number} states {Counts.Of(format.Channels, "channel", "channels")} in its WAVEFORMATEX, but its {stream.Codec} frames hold {Counts.Number(stream.Channels)}.", anchor);
            }
        }
    }

    // How the header protects a stream: its Encrypted Content Flag (section 3.3), the Content Encryption Object and the Extended Content Encryption
    // Object, which cover the whole file, and the records of the Advanced Content Encryption Object that name the stream or 0. Whatever protects it,
    // its media objects are taken as encrypted: a stream the flag does not mark may still have payloads that the file's object encrypts. The Digital
    // Signature Object protects nothing.
    private static StreamProtection? ProtectionOf(State state, StreamEntry stream)
    {
        List<ProtectionObject> objects = [.. state.Protections.Where(p => p.Covers(stream.Number))];
        if (!stream.IsEncrypted && objects.Count == 0)
        {
            return null;
        }

        return new StreamProtection
        {
            Scheme = objects.Count > 0 ? objects[0].Scheme : ProtectionSchemes.StreamFlag,
            IsEncrypted = true,
            Systems = [.. objects.SelectMany(p => p.Systems).Distinct()],
        };
    }

    // An encrypted stream is described by its WAVEFORMATEX and codec-specific data, with no media object handed to the codec parser: ciphertext
    // is no valid coding.
    private static void RouteEncrypted(State state, StreamEntry stream, string codec, WaveFormat format, StreamProtection protection, Node anchor)
    {
        state.Findings.AddNow(Severity.Info, "asf.codec-not-analyzed",
            $"Stream {stream.Number} is encrypted, so its media objects cannot be analyzed; the stream is described by its header.", anchor);
        // The PCM parser describes samples; ciphertext has none to count, so the header's own account stands.
        CodecConfiguration? configuration = codec == WaveFormatRoutes.PcmSamples ? null : ConfigurationOf(state, stream, format);
        int before = state.Context.Streams.Count;
        if (configuration is not null)
        {
            // The Data Object is shared by every stream of the file, so it is never the first node of one: ParsePackets marks the node a stream starts
            // at, and that mark is undone here for a codec parser that starts its stream at the node it was handed.
            NodeKind dataKind = state.DataNode!.Kind;
            state.Context.ParsePackets(codec, state.DataNode, [], configuration with { AreSamplesEncrypted = true, Source = state.Reader });
            state.DataNode.Kind = dataKind;
        }

        if (state.Context.Streams.Count == before)
        {
            AddProtectedStream(state, stream);
            return;
        }

        for (int i = before; i < state.Context.Streams.Count; i++)
        {
            state.Context.UpdateStream(state.Context.Streams[i], state.Context.Streams[i] with { Protection = protection });
        }
    }

    // The stream of a protected stream that no codec parser describes (a coding without a parser, video, a stream without a readable
    // WAVEFORMATEX): the header's own account of it, so that its protection is reported all the same.
    private static void AddProtectedStream(State state, StreamEntry stream)
    {
        if (ProtectionOf(state, stream) is not { } protection)
        {
            return;
        }

        AddHeaderStream(state, stream, "frames not read: encrypted", Explain.EncryptedStream, Topics.AsfContentProtection, protection);
    }

    // A stream the header describes and no codec parser does: the figures of its WAVEFORMATEX, under a node of the Data Object.
    private static void AddHeaderStream(State state, StreamEntry stream, string value, string description, string? topic, StreamProtection? protection)
    {
        Node parent = state.DataNode ?? stream.Properties!;
        string name = stream.Format is { } format && stream.IsAudio ? CodecNameOf(format.EffectiveTag) : stream.TypeName;
        Node node = parent.Add(new Node($"Stream {stream.Number}", parent.Offset, parent.Length, NodeValue.Text(value))
        {
            Kind = NodeKind.Stream,
            Description = description,
            Topic = topic,
        });
        double duration = DurationOf(state) ?? 0;
        state.Context.AddStream(new StreamInfo
        {
            Nodes = [node],
            Codec = name,
            SampleRate = stream.Format?.SamplesPerSecond ?? 0,
            Channels = stream.Format?.Channels ?? 0,
            Protection = protection,
            Kind = stream.IsAudio ? StreamKind.Audio : stream.Type == AsfGuids.VideoMedia ? StreamKind.Video : StreamKind.Other,
            Duration = duration,
        });
    }

    // Records of the Advanced Content Encryption Object that name a stream the header does not describe.
    private static void CheckEncryptedStreams(State state)
    {
        foreach (ProtectionObject protection in state.Protections)
        {
            foreach ((int number, Node node) in protection.Streams)
            {
                if (number != 0 && state.Stream(number) is null)
                {
                    state.Findings.AddNow(Severity.Info, "asf.encrypted-object-unknown-stream",
                        $"An Encrypted Object Record names stream {number}, which no Stream Properties Object describes; the record protects nothing in this file.", node);
                }
            }
        }
    }

    // The writer of the file, from the way it lays out the header. The Windows Media Format SDK's writer and
    // Media Foundation's ASF sink each stamp a version attribute of their own (WMFSDKVersion,
    // MediaFoundationVersion), and the SDK's files alone carry a Codec List Object and a Compatibility Object
    // (the files the project encoded with them, tests/fixtures/asf, wmvcore 12.0.26100). What tells the writers apart
    // is that attribute and those two objects. A Language List, Extended Stream Properties, a Metadata Object, a Padding
    // Object and Stream Bitrate Properties are in the files of both writers (all 35 Windows fixtures: 24 SDK, 11 Media Foundation), so they tell nothing apart;
    // Media Foundation's rule still requires them, so that its medium confidence does not rest on one attribute and two
    // absences. The objects are the specification's, but that a writer chooses them is a habit, not a rule, so the
    // evidence is medium. It names the writer, which drives whatever codec it was asked for; a name the file states
    // (WMFSDKVersion) is a low claim by itself.
    private static void AddWriterEvidence(State state)
    {
        if (state.HeaderNode is null || state.HeaderExtensionNode is not { } extension)
        {
            return;
        }

        bool codecList = state.HeaderGuids.Contains(AsfGuids.CodecList);
        bool compatibility = state.HeaderGuids.Contains(AsfGuids.Compatibility);
        bool bothWrite = state.HeaderGuids.Contains(AsfGuids.LanguageList) && state.HeaderGuids.Contains(AsfGuids.ExtendedStreamProperties)
            && state.HeaderGuids.Contains(AsfGuids.Metadata) && state.HeaderGuids.Contains(AsfGuids.Padding)
            && state.HeaderGuids.Contains(AsfGuids.StreamBitrateProperties);

        if (state.SdkVersion is { } version && compatibility && codecList)
        {
            state.Context.AddEncoderClaim(new EncoderClaim($"Windows Media Format SDK {version}", state.SdkVersionNode ?? extension,
                $"ASF header layout of the Windows Media Format SDK's writer: WMFSDKVersion {version}, a Codec List Object and a Compatibility Object, which the files of Media Foundation's ASF sink lack{WriterSettings(state)}",
                ClaimRole.Writer)
            {
                Confidence = Confidence.Medium,
                IsLayout = true,
            });
        }
        else if (state.MediaFoundationVersion is { } foundation && state.SdkVersion is null && !codecList && !compatibility && bothWrite)
        {
            state.Context.AddEncoderClaim(new EncoderClaim($"Media Foundation {foundation}", state.MediaFoundationVersionNode ?? extension,
                $"ASF header layout of Media Foundation's ASF sink: MediaFoundationVersion {foundation} and none of WMFSDKVersion, a Codec List Object and a Compatibility Object, which the files of the Windows Media Format SDK's writer have, with the Language List, Extended Stream Properties, Metadata, Padding and Stream Bitrate Properties objects, which both Microsoft writers write{WriterSettings(state)}",
                ClaimRole.Writer)
            {
                Confidence = Confidence.Medium,
                IsLayout = true,
            });
        }
    }

    // What the writer says about its settings, in the Codec List Object (its text for people) and the IsVBR
    // attribute. It is the writer's statement, not something read from the audio.
    private static string WriterSettings(State state)
    {
        var parts = new List<string>();
        foreach ((string name, string description, int type) in state.Codecs)
        {
            if (type == 2 && (name.Length > 0 || description.Length > 0))
            {
                parts.Add($"codec list \"{name}\", \"{description}\"");
                break;
            }
        }

        // The header layout is the file's: what the writer says of the first audio stream stands for it.
        if (state.IsVbrOf(state.Streams.FirstOrDefault(s => s.IsAudio)?.Number ?? 0) is { } isVbr)
        {
            parts.Add($"IsVBR {(isVbr ? "true" : "false")}");
        }

        return parts.Count == 0 ? string.Empty : $". The writer states {string.Join("; ", parts)}";
    }

    // The play duration less the preroll (section 3.2), in 100 ns ticks and integers, where the file states them and a length is left.
    private static ulong? LengthTicks(State state)
    {
        if (state.FilePropertiesNode is null || state.IsBroadcast || state.PlayDuration == 0)
        {
            return null;
        }

        ulong preroll = state.Preroll > ulong.MaxValue / 10_000 ? ulong.MaxValue : state.Preroll * 10_000;
        return state.PlayDuration > preroll ? state.PlayDuration - preroll : null;
    }

    private static double? DurationOf(State state) => LengthTicks(state) / 10_000_000.0;

    // The same length in samples per channel at the stream's rate, in integers: ticks x rate / 10,000,000, rounded to the nearest with halves up.
    private static long? SamplesOf(State state, int rate)
    {
        if (rate <= 0 || LengthTicks(state) is not { } ticks)
        {
            return null;
        }

        UInt128 samples = (((UInt128)ticks * (uint)rate) + 5_000_000) / 10_000_000;
        return samples > long.MaxValue ? null : (long)samples;
    }

    private static CodecConfiguration? ConfigurationOf(State state, StreamEntry stream, WaveFormat format)
    {
        Node parent = stream.CodecSpecific ?? stream.TypeSpecific ?? stream.Properties!;
        byte[] data = [];
        long offset = stream.CodecSpecific?.Offset ?? parent.Offset;
        if (stream.CodecSpecificLength > 0)
        {
            data = state.Reader.ReadBytesAt(stream.CodecSpecificOffset, stream.CodecSpecificLength);
        }

        var mapped = new MappedBytes(data, offset);
        return new CodecConfiguration(mapped, parent)
        {
            Duration = DurationOf(state),
            DurationSamples = SamplesOf(state, (int)Math.Min(format.SamplesPerSecond, int.MaxValue)),
            IsVbr = state.IsVbrOf(stream.Number),
            Format = new AudioFormat(format.EffectiveTag, format.Channels, format.SamplesPerSecond, format.AverageBytesPerSecond, format.BlockAlign, format.BitsPerSample)
            {
                ChannelMask = format.ChannelMask,
                ValidBitsPerSample = format.ValidBits,
                StreamNumber = stream.Number,
            },
        };
    }
}
