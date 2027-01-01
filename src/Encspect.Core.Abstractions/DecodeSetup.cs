namespace Encspect.Core;

// What the parser states when it starts a session (AnalysisContext.StartDecoding).
public sealed record DecodeSetup
{
    // The parser's node of the stream, the first of StreamInfo.Nodes: findings about the whole stream point to it.
    public required Node Stream { get; init; }

    // The session starts somewhere else than at the stream's beginning (after bytes that are no audio, a lost unit or a stream of another configuration), though no frame of its
    // own is missing before its first: a decoder whose first output depends on what was before leaves it out of the measurements, and writes it.
    public bool StartsLate { get; init; }

    public required int Channels { get; init; }

    // State the parser built and its decoder needs again (the Vorbis setup model), which the host passes on unread: an analysis's own object, so that the parser and its decoder
    // share it without a static cache. Null for a coding that has none.
    public object? Shared { get; init; }

    // The width of a sample in the canonical layout's terms: ceil(BitsPerSample / 8) bytes are what the checksums hash, which
    // sets the per-sample charge (DecodeWork.ForSample) and its floor. For DSD, 8, with one byte of DSD per channel as one sample.
    public required int BitsPerSample { get; init; }

    // The samples per channel the parser counts in the stream, or null where it cannot tell.
    public long? Samples { get; init; }

    // The configuration as the parser read it (FLAC's STREAMINFO block, ALAC's magic cookie, a TTA header), which
    // the decoder reads with the parser's code; null for a coding whose frames carry it (TrueHD's major sync).
    public MappedBytes? Configuration { get; init; }

    // The WAVEFORMATEX a container states (ASF's WMA Lossless, WAV's PCM), or null. Monkey's Audio gives the fmt chunk of its stored WAV header when it holds a channel mask.
    public AudioFormat? Format { get; init; }

    // How the samples of a PCM data chunk are laid out (WAV, Wave64, AIFF), for the decoder "pcm"; null for every other coding.
    public PcmCoding? Pcm { get; init; }

    // How the blocks of an ADPCM or GSM 6.10 data chunk are laid out (WAV, AIFF-C), for the decoders "adpcm" and "gsm610"; null for every other coding.
    public BlockCoding? Block { get; init; }

    // The reason the stream must not be decoded where the format makes the parser itself refuse it (Opus's first page, RFC 7845 section 4.5): the session starts, reports
    // decode.not-possible with this text and decodes nothing. Null for a stream that is decoded.
    public string? Refusal { get; init; }

    // True where the stream decodes to DSD, whose unit is the byte of eight 1-bit samples of one channel (SampleFormat.Dsd, BitsPerSample 8); the measurements convert it
    // to PCM (docs/design/dsd-to-pcm.md).
    public bool IsDsd { get; init; }

    // True where the stream's decoded audio is a lossy coding's output (a WavPack hybrid file without its correction
    // file); the host copies it into StreamVerification.IsLossy.
    public bool IsLossy { get; init; }

    // True where the stream's audio is checked together with its correction file, a consistent pair (StreamVerification.IsCorrected).
    public bool HasCorrection { get; init; }

    // Set for a session that only measures: its measurements replace those of the named session's stream. A parser uses it where a check known only at the end says that the
    // audio that session measured cannot be trusted and another decode of the same coded data can: it starts this session after that one's Finish, feeds it as any other and
    // calls Finish with no checksums. The host takes nothing from it but the measurements: no verification, nothing to the front end's sink and no finding but an error. Its
    // decoding earns work as any session's; its measurements have a budget of their own, of the size of the analysis's, which all such sessions share. A session is replaced once
    // at most; where nothing is measured or one has replaced it already, the new session decodes nothing. Where the new session does not end with the stream measured, the stream
    // has no figures, and the record says why: the replaced ones never come back.
    public IDecodeSession? ReplacesMeasurementsOf { get; init; }
}

// The unit the coding decodes one at a time, as the parser read it: a frame, a block or an access unit; a packet where
// the coding's frames are not byte-aligned (WMA Lossless), whose decoder then finds the frames with the parser's code.
//
// Bytes: the unit's bytes, mapped to the file. NodeName, with the file range of Bytes, names the parser's node of the
// unit (equal in name, offset and length), which the host builds for a finding only when one is reported.
// FirstSample: the unit's position in the stream in samples per channel. Samples: how many the parser says it codes.
public readonly record struct CodedFrame(MappedBytes Bytes, string NodeName, long FirstSample, int Samples)
{
    // A few bytes of the stream that follow the unit, for a decoder that reads ahead of the end of its unit: the range coder of Monkey's Audio's older versions takes the two
    // bytes after an array, and the frames of version 3.80 follow each other bit by bit, so the last bits of a frame are in the first word of the next. Null where the parser gives
    // none or the data ends with the unit. Valid only during the call, like Bytes.
    public MappedBytes? Following { get; init; }

    // The parser found the frame damaged in its syntax: cut, or unreadable in part. The decoder still decodes what it can, so a
    // whole-stream checksum then says the audio differs. Nothing is withheld from the measurements for it (docs/design/damaged-units.md); a cut FLAC frame is IsInDoubt too.
    public bool IsDamaged { get; init; }

    // The parser compared a checksum over the unit that counts (docs/design/damaged-units.md, "Which failures count") and it failed, or it is
    // missing where the format states one. The unit is still decoded and written; the host leaves its positions out of the measurements as
    // withheld samples ("checksum failed") and the measurements resume after them as after a gap. Set beside IsDamaged where that also holds. A codec parser of packets also sets it
    // from MappedBytes.FailsChecksum, the container's own check over the packet (an Ogg page CRC, a Matroska CRC-32 element).
    // The MPEG audio parser also sets it on a Layer III frame that reads main data out of a frame that fails its CRC-16.
    public bool FailsChecksum { get; init; }

    // No checksum failed, but what the unit decodes is in doubt (docs/design/measured-bound.md): main data from a frame that cannot be read or from before lost sync, a frame
    // that does not end where the next one starts, one without a CRC-16 whose channel mode differs from its neighbors', a cut FLAC frame, an ALAC frame that shows what no
    // encoder known writes, or a WMA Lossless frame after unread ones. It is treated as FailsChecksum is, with the reason "damaged data"; where both hold, the unit is
    // "checksum failed".
    public bool IsInDoubt { get; init; }

    // Why the unit and what depends on it are left out of the measurements, or null.
    public WithholdReason? Doubt => FailsChecksum ? WithholdReason.ChecksumFailed : IsInDoubt ? WithholdReason.DamagedData : null;

    // The parser's walk stored the frame's warm-up samples and residuals in the buffers the session lent (Lend), so the
    // decoder does not read them again: it takes them from DecodeContext.LentBuffers.
    public bool IsWalked { get; init; }

    // The node a finding about the unit points to, where the unit is no node of the tree (a slice of a PCM data chunk); null where
    // NodeName with the range of Bytes names the parser's node.
    public Node? Node { get; init; }

    // The matching block of the stream's correction file, where the parser found one for this unit (a hybrid WavPack block and the correction block that
    // belongs to it, whose checksum holds), as bytes of the correction file; null where the unit has none. Valid only during the call, like Bytes.
    public MappedBytes? Correction { get; init; }

    // The parser could not read the unit at all (its syntax breaks) and reported that itself. The host counts it as not decoded, so the
    // stream is incomplete, and reports nothing more; the decoder is not called for it, and the next unit it is given has FollowsGap set, so a
    // decoder that carries state from unit to unit does not decode on stale state.
    public bool IsUnreadable { get; init; }

    // The unit's own coded audio cannot be decoded, but a part of it that the next units' output depends on can (the DTS core under a lossless frame that cannot be
    // read). The decoder takes that part for its state and writes nothing; the host counts the unit as not decoded, and does not tell the next unit that it follows
    // a gap, as the state is not lost.
    public bool IsStateOnly { get; init; }

    // The unit's bytes that the caller no longer holds and so does not pass in Bytes, whose FileStart and FileEnd still say where they lie: a parser that keeps units for
    // later releases their data. The host counts them as it counts Bytes.
    public int ReleasedBytes { get; init; }

    // Bytes holds no byte of the file: the parser made it up (the silence of a wavl list's slnt chunk). The unit is decoded and charged as any other, but earns the budgets
    // nothing, since a few bytes can state billions of such samples.
    public bool HasNoFileBytes { get; init; }

    // Frames the parser counted in the stream were lost before this one (a gap, a resync), so the decoder resets
    // what it carries from frame to frame and the whole-stream checksums cannot be compared.
    public bool FollowsGap { get; init; }
}
