using Encspect.Core;

namespace Encspect.Formats.Aac;

// auth_extension() (ISO/IEC 14496-3:2019/Amd 1:2026 4.5.2.17, Tables 4.165 to 4.171) of an EXT_AUTH_DATA payload and authExtension() (ISO/IEC 23003-3:2020/Amd 2:2026 7.19, Tables 157
// to 163) of a USAC extension element. The two differ in authExtConfig(), where AAC's authExtConfigAAC() lists extension types its own way, and in the long time of authTimestamp().
// The branch of authExtConfigAAC() for AAC IIF is not read, since AAC IIF's access units are not. Nothing is verified.
internal sealed partial class BlockReader
{
    private const string AuthNode = "Authentication Extension";

    // authResilienceLevelMax by authSequence and authID, each as ((sequence << 8 | id) << 4 | level) in ascending order, which authExtSig() of a later unit needs. The array is replaced
    // and never changed, so a reference to it is a snapshot.
    private int[] _authLevels = [];
    private int[] _authLevelsBefore = [];

    // The levels in force before the block read last.
    public int[] AuthLevelsBefore => _authLevelsBefore;

    public void RestoreAuthLevels(int[] levels) => _authLevels = levels;

    // EXT_AUTH_DATA: fill_nibble '0000', auth_extension() and its byte alignment. Table 4.59 has the case return auth_extension()'s bytes alone; the byte of the type and the nibble
    // belongs to the payload too, as in the other payloads. Returns the bytes it takes: all count bytes left where its end cannot be known.
    private int AuthData(ref AacBits bits, Node? n, int count, int start)
    {
        int nibble = (int)bits.Read(4);
        Field(n, "Fill Nibble", start + 4, start + 8, NodeValue.Integer(nibble), Explain.FillNibble);
        if (nibble != 0)
        {
            Soft("aac.auth-fill-nibble", $"an authentication payload whose fill nibble is {nibble}, where the specification requires 0", start + 4, start + 8, "Fill Nibble");
        }

        int used = AuthExtension(ref bits, n, isUsac: false) ? (bits.Original - start + 7) / 8 : count;
        bits.MoveTo(start + (used * 8));
        return used;
    }

    // The payload of a USAC extension element of type 15, of length bytes. Returns whether it was read to its end; where it was not, its bytes are shown too.
    private bool UsacAuthExtension(ref AacBits bits, Node? n, int start, int length)
    {
        int end = start + (length * 8);
        int saved = bits.Narrow(end);
        try
        {
            if (!AuthExtension(ref bits, n, isUsac: true))
            {
                return false;
            }

            if (end - bits.Original >= 8)
            {
                Soft("aac.auth-trailing", $"an authentication payload with {Counts.Bits(end - bits.Original)} after its last entry", start, end, "Payload", Severity.Info);
                return false;
            }

            return true;
        }
        catch (BlockOverrun)
        {
            Soft("aac.auth-unreadable", "an authentication payload that ends inside an entry", start, end, "Payload");
            return false;
        }
        finally
        {
            bits.Restore(saved);
        }
    }

    // False where a signature's configuration is missing, so the entries' end is not known.
    private bool AuthExtension(ref AacBits bits, Node? parent, bool isUsac)
    {
        Node? n = Scratch();
        int start = bits.Original;
        bool reserved = false;
        bool withoutConfig = false;
        long entries = AuthEscaped(ref bits, n, "Entries", Explain.AuthEntries, 4, 4, 4, unit: null, add: 1);
        for (int i = 0; i < entries && !withoutConfig; i++)
        {
            Node? entry = n is null ? null : Scratch();
            int at = bits.Original;
            int sequence = (int)bits.Read(1);
            Int(entry, "Authentication Sequence", at, at + 1, sequence, Explain.AuthSequence);
            int type = (int)bits.Read(3);
            Field(entry, "Entry Type", at + 1, at + 4, entry is null ? null : NodeValue.Text($"{type} ({AuthTypeName(type)})"), Explain.AuthEntryType);
            switch (type)
            {
                case 0:
                    reserved |= AuthConfig(ref bits, entry, isUsac, sequence);
                    break;
                case 1:
                    (bool odd, bool missing) = AuthSignature(ref bits, entry, sequence);
                    reserved |= odd;
                    withoutConfig = missing;
                    break;
                case 2:
                    AuthUuid(ref bits, entry);
                    break;
                case 3:
                    reserved |= AuthTimestamp(ref bits, entry, isUsac);
                    break;
                case 4:
                    AuthResilienceTag(ref bits, entry);
                    break;
                case 5:
                    AuthId(ref bits, entry);
                    AuthEscaped(ref bits, entry, "Access Unit Counter", Explain.AuthCounter, 8, 16, 16);
                    break;
                default:
                    reserved = true;
                    break;
            }

            if (n is not null)
            {
                Close(n, entry!, AuthTypeName(type), at, bits.Original, null, Explain.AuthEntry, Topics.MediaAuthenticity);
            }
        }

        if (parent is not null)
        {
            Close(parent, n!, AuthNode, start, bits.Original, $"{Counts.Of(entries, "entry", "entries")}", Explain.AuthExtension, Topics.MediaAuthenticity);
        }

        if (reserved)
        {
            Soft("aac.auth-reserved-value", "an authentication extension with a value the specification reserves", start, bits.Original, AuthNode, Severity.Info);
        }

        if (withoutConfig)
        {
            Soft("aac.auth-signature-without-config", "an authentication signature for a sequence whose configuration was not read before it", start, bits.Original, AuthNode, Severity.Info);
        }

        return !withoutConfig;
    }

    private static string AuthTypeName(int type) => type switch
    {
        0 => "AUTH_START",
        1 => "AUTH_SIG",
        2 => "AUTH_UUID",
        3 => "AUTH_TIME",
        4 => "AUTH_RESILIENCE",
        5 => "AUTH_SEQUENCE_AU_COUNTER",
        _ => "reserved",
    };

    private int AuthId(ref AacBits bits, Node? n)
    {
        int at = bits.Original;
        int id = (int)bits.Read(8);
        Int(n, "Authentication ID", at, at + 8, id, Explain.AuthId);
        return id;
    }

    // authExtConfig() and authExtConfigAAC(). Returns whether a value is reserved.
    private bool AuthConfig(ref AacBits bits, Node? n, bool isUsac, int sequence)
    {
        int id = AuthId(ref bits, n);
        int at = bits.Original;
        long hash = AuthEscaped(ref bits, null, string.Empty, string.Empty, 4, 8, 8);
        Field(n, "Hash Type", at, bits.Original, n is null ? null : NodeValue.Text($"{hash} ({HashName(hash)})"), Explain.AuthHashType);
        AuthEscaped(ref bits, n, "Key ID", Explain.AuthKeyId, 3, 8, 8);
        bool addTypes = isUsac && AuthFlag(ref bits, n, "HasAdditionalExtensionTypes", Explain.AuthAddTypes);
        at = bits.Original;
        long provider = AuthEscaped(ref bits, null, string.Empty, string.Empty, 8, 8, 16);
        Field(n, "Provider ID", at, bits.Original, n is null ? null : NodeValue.Text(provider switch { 0 => "0 (the source URI)", 1 => "1 (message digest only)", _ => $"{provider}" }), Explain.AuthProviderId);
        if (provider == 0)
        {
            at = bits.Original;
            int length = (int)bits.Read(8) + 1;
            Int(n, "Source URI Length", at, at + 8, length, Explain.AuthUriLength, "bytes");
            at = bits.Original;
            byte[] uri = AuthBytes(ref bits, length);
            Field(n, "Source URI", at, bits.Original, n is null ? null : AuthText(uri), Explain.AuthUri);
        }

        at = bits.Original;
        int levels = (int)bits.Read(4);
        Int(n, "Resilience Levels", at, at + 4, levels, Explain.AuthLevelMax);
        AuthFlag(ref bits, n, "HasAccessUnitCounter", Explain.AuthHasCounter);
        AuthFlag(ref bits, n, "IsFirstSequence", Explain.AuthFirstSequence);
        AuthFlag(ref bits, n, "IsAuthenticationCrc", Explain.AuthCrc);
        SetAuthLevels((sequence << 8) | id, levels);
        if (!isUsac)
        {
            addTypes = AuthFlag(ref bits, n, "HasAdditionalExtensionTypes", Explain.AuthAddTypes);
        }

        if (addTypes)
        {
            AuthFlag(ref bits, n, "IsInclusion", Explain.AuthInclusion);
            at = bits.Original;
            int count = (int)bits.Read(isUsac ? 7 : 3) + 1;
            Int(n, "Extension Type Count", at, bits.Original, count, Explain.AuthTypeCount);
            for (int i = 0; i < count; i++)
            {
                if (isUsac)
                {
                    AuthFlag(ref bits, n, "IsConfigExtension", Explain.AuthConfigExtension);
                    AuthEscaped(ref bits, n, "Extension Type", Explain.AuthExtensionType, 7, 8, 16);
                }
                else
                {
                    at = bits.Original;
                    int type = (int)bits.Read(4);
                    Field(n, "Extension Type", at, at + 4, n is null ? null : NodeValue.Text($"{type} ({AacTables.ExtensionTypeName(type)})"), Explain.AuthExtensionType);
                }
            }
        }

        return hash > 4;
    }

    private static string HashName(long hash) => hash switch
    {
        0 => "SHA-1",
        1 => "SHA-224",
        2 => "SHA-256",
        3 => "SHA-384",
        4 => "SHA-512",
        _ => "reserved",
    };

    // authExtSig(). The number of signatures follows from the resilience levels of the sequence's authExtConfig(); without one the rest of the entry is not read.
    private (bool Reserved, bool WithoutConfig) AuthSignature(ref AacBits bits, Node? n, int sequence)
    {
        int id = AuthId(ref bits, n);
        bool partial = AuthFlag(ref bits, n, "IsPartial", Explain.AuthPartial);
        int at = bits.Original;
        int abr = (int)bits.Read(2);
        Field(n, "Adaptive Bitrate", at, at + 2, n is null ? null : NodeValue.Text(abr switch { 0 => "0 (none)", 1 => "1 (up and down)", 2 => "2 (up, down, minimum and maximum)", _ => "3 (reserved)" }), Explain.AuthAbr);
        bool reserved = abr == 3;
        int signatures = 1;
        if (abr != 0)
        {
            at = bits.Original;
            int extreme = (int)bits.Read(2);
            Int(n, "Adaptive Bitrate Position", at, at + 2, extreme, Explain.AuthAbrPosition);
            reserved |= extreme == 3;
            signatures = abr switch
            {
                1 => extreme == 1 ? 2 : 3,
                2 => extreme switch { 1 => 3, 2 => 4, _ => 5 },
                _ => 1,
            };
        }

        int key = (sequence << 8) | id;
        int found = AuthLevelsOf(key);
        if (found < 0)
        {
            return (reserved, true);
        }

        for (int level = 0; level <= found; level++)
        {
            for (int i = 0; i < signatures; i++)
            {
                Node? signature = n is null ? null : Scratch();
                int start = bits.Original;
                int length;
                if (partial)
                {
                    AuthFlag(ref bits, signature, "IsSegmentStart", Explain.AuthSegmentStart);
                    AuthFlag(ref bits, signature, "IsSegmentStop", Explain.AuthSegmentStop);
                    at = bits.Original;
                    length = (int)bits.Read(5) + 1;
                }
                else
                {
                    at = bits.Original;
                    length = (int)bits.Read(7) + 1;
                }

                Int(signature, "Length", at, bits.Original, length, Explain.AuthSignatureLength, "bytes");
                at = bits.Original;
                byte[] value = AuthBytes(ref bits, length);
                Field(signature, "Value", at, bits.Original, signature is null ? null : NodeValue.Text(Convert.ToHexStringLower(value)), partial ? Explain.AuthSignaturePartial : Explain.AuthSignatureValue);
                if (n is not null)
                {
                    Close(n, signature!, "Signature", start, bits.Original, $"level {level}, {Counts.Bytes(length)}", Explain.AuthSignature);
                }
            }
        }

        return (reserved, false);
    }

    private void AuthUuid(ref AacBits bits, Node? n)
    {
        bool first = AuthFlag(ref bits, n, "IsSegmentStart", Explain.AuthUuidStart);
        bool last = AuthFlag(ref bits, n, "IsSegmentStop", Explain.AuthUuidStop);
        int at = bits.Original;
        int length = (int)bits.Read(4) + 1;
        Int(n, "Length", at, at + 4, length, Explain.AuthUuidLength, "bytes");
        at = bits.Original;
        byte[] uuid = AuthBytes(ref bits, length);
        if (n is not null)
        {
            string text = Convert.ToHexStringLower(uuid);
            if (first && last && length == 16)
            {
                text = $"{text[..8]}-{text[8..12]}-{text[12..16]}-{text[16..20]}-{text[20..]}";
            }

            Field(n, "UUID", at, bits.Original, NodeValue.Text(text), Explain.AuthUuid);
        }
    }

    // authTimestamp(). Returns whether the time type is reserved.
    private bool AuthTimestamp(ref AacBits bits, Node? n, bool isUsac)
    {
        AuthId(ref bits, n);
        int at = bits.Original;
        int type = (int)bits.Read(7);
        Field(n, "Time Type", at, at + 7, n is null ? null : NodeValue.Text(type switch { 0 => "0 (authTimeLong)", 1 => "1 (authTimeShort)", 2 => "2 (authTimeTAI)", _ => $"{type} (reserved)" }), Explain.AuthTimeType);
        string offset = AuthFlag(ref bits, n, "IsOffsetInSamples", Explain.AuthOffsetInSamples) ? "samples" : "ms";
        switch (type)
        {
            case 0:
                AuthEscaped(ref bits, n, "Time", Explain.AuthTime, isUsac ? 12 : 28, isUsac ? 16 : 32, isUsac ? 32 : 0, "s");
                at = bits.Original;
                Int(n, "Time Offset", at, at + 12, bits.Read(12), Explain.AuthTimeOffset, offset);
                return false;
            case 1:
                AuthEscaped(ref bits, n, "Time Since Long Time", Explain.AuthTimeShort, 4, 8, 8, "s");
                AuthEscaped(ref bits, n, "Time Offset", Explain.AuthTimeOffsetShort, 4, 8, 8, offset);
                return false;
            case 2:
                at = bits.Original;
                ulong tai = ((ulong)bits.Read(32) << 32) | bits.Read(32);
                Field(n, "TAI Timestamp", at, bits.Original, NodeValue.Hex(tai, 16), Explain.AuthTai);
                at = bits.Original;
                Field(n, "Status Bits", at, at + 8, NodeValue.Hex((ulong)bits.Read(8), 2), Explain.AuthTaiStatus);
                return false;
            default:
                return true;
        }
    }

    private void AuthResilienceTag(ref AacBits bits, Node? n)
    {
        AuthId(ref bits, n);
        int at = bits.Original;
        int count = (int)bits.Read(4);
        Int(n, "Level Count", at, at + 4, count, Explain.AuthLevelCount);
        for (int i = 0; i < count; i++)
        {
            at = bits.Original;
            Int(n, "Resilience Level", at, at + 4, bits.Read(4), Explain.AuthLevel);
        }
    }

    private bool AuthFlag(ref AacBits bits, Node? n, string name, string description)
    {
        int at = bits.Original;
        bool value = bits.ReadBit();
        Field(n, name, at, at + 1, n is null ? null : NodeValue.Boolean(value), description);
        return value;
    }

    // escapedValue (ISO/IEC 23003-3 5.2) of up to 60 bits; bits3 of 0 ends it after the second group. add is added to the value shown and returned.
    private long AuthEscaped(ref AacBits bits, Node? n, string name, string description, int bits1, int bits2, int bits3, string? unit = null, int add = 0)
    {
        int at = bits.Original;
        long value = bits.Read(bits1);
        if (value == (1L << bits1) - 1)
        {
            long more = bits.Read(bits2);
            value += more;
            if (more == (1L << bits2) - 1 && bits3 > 0)
            {
                value += bits.Read(bits3);
            }
        }

        Int(n, name, at, bits.Original, value + add, description, unit);
        return value + add;
    }

    private static byte[] AuthBytes(ref AacBits bits, int length)
    {
        var bytes = new byte[length];
        for (int i = 0; i < length; i++)
        {
            bytes[i] = (byte)bits.Read(8);
        }

        return bytes;
    }

    // A URI (RFC 3986) is ASCII; anything else is shown as hexadecimal.
    private static NodeValue AuthText(byte[] bytes) =>
        NodeValue.Text(bytes.All(b => b is > 0x20 and < 0x7F) ? System.Text.Encoding.ASCII.GetString(bytes) : Convert.ToHexStringLower(bytes));

    private int AuthLevelsOf(int key)
    {
        foreach (int packed in _authLevels)
        {
            if (packed >> 4 == key)
            {
                return packed & 15;
            }
        }

        return -1;
    }

    private void SetAuthLevels(int key, int levels)
    {
        if (AuthLevelsOf(key) != levels)
        {
            _authLevels = [.. _authLevels.Where(packed => packed >> 4 != key).Append((key << 4) | levels).Order()];
        }
    }
}
