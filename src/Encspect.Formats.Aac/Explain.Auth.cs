namespace Encspect.Formats.Aac;

// The fields of auth_extension() (ISO/IEC 14496-3:2019/Amd 1:2026) and authExtension() (ISO/IEC 23003-3:2020/Amd 2:2026). Encspect reads them and verifies no signature.
internal static partial class Explain
{
    public const string AuthExtension = "The authentication extension: data an authentication system carries beside the audio, such as the start of a signed sequence and its signatures (ISO/IEC 14496-3:2019/Amd 1:2026 4.5.2.17, ISO/IEC 23003-3:2020/Amd 2:2026 7.19). Encspect reads the fields and verifies nothing.";
    public const string ExtensionTypeAdd = "extension_type_add: added to 15 to give the extension type, so that more types fit than extension_type's four bits hold (ISO/IEC 14496-3:2019/Amd 1:2026 Table 4.59).";
    public const string AuthEntries = "numAuthExtMinus1 plus one: how many entries the authentication extension holds.";
    public const string AuthEntry = "One entry of the authentication extension, of the type it states.";
    public const string AuthSequence = "authSequence: which of two authentication sequences, which may overlap, the entry belongs to.";
    public const string AuthEntryType = "authExtType: what the entry holds: 0 the start and configuration of a sequence, 1 signatures, 2 a UUID, 3 a timestamp, 4 resilience levels, 5 the access unit counter; 6 and 7 are reserved.";
    public const string AuthId = "authID: names the combination of hash algorithm, provider and key that the entry belongs to.";
    public const string AuthHashType = "authHashType: the hash algorithm the signatures use: 0 SHA-1, 1 SHA-224, 2 SHA-256, 3 SHA-384, 4 SHA-512; other values are reserved.";
    public const string AuthKeyId = "authKeyID: the provider's key that the signatures use; 0 where the hash needs no key. Its values are the provider's own.";
    public const string AuthAddTypes = "authAddExtTypes: whether a list of extension types that are included in or left out of the signed data follows.";
    public const string AuthProviderId = "authProvID: the provider of the authentication system: 0 names it by the source URI, 1 is a message digest only, other values are registered.";
    public const string AuthUriLength = "authSourceURILengthMinus1 plus one: the length of the source URI in bytes.";
    public const string AuthUri = "authSourceURI: a URI (RFC 3986) that names the provider, shown as text where it is ASCII and as hexadecimal otherwise.";
    public const string AuthLevelMax = "authResilienceLevelMax: how many resilience levels, beside the default sequence, the sequence's signatures cover.";
    public const string AuthHasCounter = "hasAuthSequenceAUCounter: whether every access unit of the sequence carries its counter.";
    public const string AuthFirstSequence = "isFirstSequence: whether the sequence overlaps no earlier one, or is the first of a set of overlapping ones.";
    public const string AuthCrc = "isAuthCRC: whether the signatures are made over a CRC-16 of the data rather than the data itself.";
    public const string AuthInclusion = "authAddExtInclusion: 1 where the listed extension types are included in the signed data, 0 where they are left out.";
    public const string AuthTypeCount = "authAddExtTypeListLengthMinus1 plus one: how many extension types are listed.";
    public const string AuthConfigExtension = "authAddExtConfigExt: 1 where the listed type is a usacConfigExtType, 0 where it is a usacExtElementType.";
    public const string AuthExtensionType = "authAddExtType: an extension type that is included in, or left out of, the signed data.";
    public const string AuthPartial = "authPartialSig: whether the signatures are sent in segments over several entries.";
    public const string AuthAbr = "authABREnable: which signatures of an adaptive bitrate set are sent: 1 for this stream and the bitrates above and below, 2 also for the maximum and minimum bitrate.";
    public const string AuthAbrPosition = "authABRBitrateAtMinMax: whether the stream's bitrate is at or next to the highest or lowest of the set, which leaves out the signatures that do not exist.";
    public const string AuthSignature = "One signature, for one resilience level.";
    public const string AuthSegmentStart = "sigSegmentStart: whether this is the first segment of the signature.";
    public const string AuthSegmentStop = "sigSegmentStop: whether this is the last segment of the signature.";
    public const string AuthSignatureLength = "The length of the signature or signature segment in bytes (sigLengthMinus1 or sigSegmentLengthMinus1 plus one).";
    public const string AuthSignatureValue = "sigComplete: the signature, shown as hexadecimal. Encspect does not verify it.";
    public const string AuthSignaturePartial = "sigPartial: a segment of a signature, shown as hexadecimal. Encspect does not verify it.";
    public const string AuthUuidStart = "uuidSegmentStart: whether these are the first bytes of a UUID.";
    public const string AuthUuidStop = "uuidSegmentStop: whether these are the last bytes of a UUID.";
    public const string AuthUuidLength = "uuidSegmentLengthMinus1 plus one: the number of UUID bytes in the entry.";
    public const string AuthUuid = "uuid: the UUID (RFC 9562) of the stream or part of it, such as to pair the audio with a video stream.";
    public const string AuthTimeType = "authTimeType: 0 a time since 2025-01-01, 1 a time since the last one of type 0, 2 a TAI timestamp (ISO/IEC 23001-17); other values are reserved.";
    public const string AuthOffsetInSamples = "authTimeOffsetType: 1 where the time offset counts samples, 0 where it counts milliseconds.";
    public const string AuthTime = "authTime: seconds counted from 2025-01-01 00:00:01 UTC.";
    public const string AuthTimeOffset = "authTimeOffset: added to authTime, the time at which the first sample of the following frames was recorded.";
    public const string AuthTimeShort = "authTimeS: seconds since the last time of type 0.";
    public const string AuthTimeOffsetShort = "authTimeOffsetS: added to the last time of type 0 and authTimeS, the time at which the first sample of the following frames was recorded.";
    public const string AuthTai = "TAI_timestamp: a timestamp in TAI (ISO/IEC 23001-17), shown as its 64 bits.";
    public const string AuthTaiStatus = "status_bits of the TAI timestamp (ISO/IEC 23001-17).";
    public const string AuthLevelCount = "numLevels: how many resilience levels the access unit belongs to.";
    public const string AuthLevel = "authResilienceLevel: a resilience level the access unit belongs to.";
    public const string AuthCounter = "authSequenceAUCounter: counts the access units of an authentication sequence from 0.";
}
