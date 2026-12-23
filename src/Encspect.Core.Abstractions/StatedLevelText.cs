namespace Encspect.Core;

// The text forms of what a tag states about gain and loudness, read in one place for the tag and container parsers (docs/design/stated-gain.md, "The routes"): a ReplayGain gain or peak
// (ReplayGain 1.0 and 2.0 specifications) and an R128 integer (RFC 7845 section 5.2.1). Numbers are read as decimal digits into integers, never through floating-point parsing.
public static class StatedLevelText
{
    // The reference ReplayGain gains aim at where the tag states none: 89 dB SPL; version 2.0 words it as -18 LUFS.
    public static readonly LevelReference ReplayGainReference = new(8900, "dB SPL");

    // The reference of the R128 tags: -23 LUFS (EBU R 128).
    public static readonly LevelReference R128Reference = new(-2300, "LUFS");

    // Larger than any figure a file states in earnest, so that hundredths fit an int with room to spare.
    private const long MaxWhole = 1_000_000;

    // The most ReplayGain fields of one tag that are read: more than any tag holds in earnest, and a bound on what a crafted one costs.
    public const int MaxReplayGainFields = 1024;

    private const string Claimed = " Written by whoever wrote the tag, not checked here.";
    private const string GainMeaning = " in dB a player adds to play it at the reference level: 89 dB SPL (ReplayGain 1.0), which ReplayGain 2.0 words as -18 LUFS, unless the tag states a reference of its own.";
    private const string PeakMeaning = " peak, stored as a fraction of full scale and listed in dB relative to full scale (ReplayGain 2.0 specification). The format does not say whether it is a sample peak or a true peak.";

    // The keys of ReplayGain, in any case: the track's and the album's gain and peak, and the reference level of the gains, an extension that names no entry of its own.
    public static bool IsReplayGainKey(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return key.StartsWith("REPLAYGAIN_", StringComparison.OrdinalIgnoreCase)
            && key[11..].ToUpperInvariant() is "TRACK_GAIN" or "ALBUM_GAIN" or "TRACK_PEAK" or "ALBUM_PEAK" or "REFERENCE_LOUDNESS";
    }

    // The entries of one tag's ReplayGain fields, in the order given, into a list: fields holds those of IsReplayGainKey, each with its text and its node. The first reference loudness
    // that reads is the reference of the gains. Returns how many fields hold no readable value, with the first of them.
    public static (int Count, string Key, string Value, Func<Node>? Node) ReplayGain(IReadOnlyList<(string Key, string Value, Func<Node> Node)> fields, string carrier, StatedLevelList into)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentException.ThrowIfNullOrEmpty(carrier);
        ArgumentNullException.ThrowIfNull(into);

        LevelReference? reference = null;
        foreach ((string key, string value, _) in fields)
        {
            if (key.EndsWith("REFERENCE_LOUDNESS", StringComparison.OrdinalIgnoreCase) && TryReference(value, out LevelReference read))
            {
                reference = read;
                break;
            }
        }

        (int Count, string Key, string Value, Func<Node>? Node) invalid = (0, string.Empty, string.Empty, null);
        foreach ((string key, string value, Func<Node> node) in fields)
        {
            string field = key.ToUpperInvariant();
            bool isAlbum = field.Contains("ALBUM", StringComparison.Ordinal);
            StatedScope scope = isAlbum ? StatedScope.Album : StatedScope.Track;
            bool readable;
            if (field.EndsWith("GAIN", StringComparison.Ordinal))
            {
                readable = TryGain(value, out int gain);
                if (readable)
                {
                    into.Add(StatedLevel.Single(StatedQuantity.Gain, gain, "dB", reference ?? ReplayGainReference, scope, field, carrier, node(),
                        (isAlbum ? "The ReplayGain album gain: the level change" + GainMeaning : "The ReplayGain track gain: the level change" + GainMeaning) + Claimed));
                }
            }
            else if (field.EndsWith("PEAK", StringComparison.Ordinal))
            {
                readable = TryPeak(value, out double fraction);
                if (readable && fraction > 0)
                {
                    into.Add(StatedLevel.Single(StatedQuantity.Peak, StatedLevel.AmplitudeHundredths(fraction), "dBFS", null, scope, field, carrier, node(),
                        (isAlbum ? "The album's" + PeakMeaning : "The track's" + PeakMeaning) + Claimed));
                }
            }
            else
            {
                readable = TryReference(value, out _);
            }

            if (!readable)
            {
                invalid = invalid.Count == 0 ? (1, field, value, node) : invalid with { Count = invalid.Count + 1 };
            }
        }

        return invalid;
    }

    // The text of the finding for ReplayGain fields that hold no readable value.
    public static string ReplayGainInvalid(int count, string key, string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        string shown = value.Length > 40 ? value[..40] + "…" : value;
        return count == 1
            ? $"{key} holds \"{shown}\", which is no gain in dB, peak or reference level, so nothing is listed for it."
            : $"{count} ReplayGain fields hold no gain in dB, peak or reference level, so nothing is listed for them; the first, {key}, holds \"{shown}\".";
    }

    // "[+-]digits[.digits]" with an optional "dB", in any case, spaces around either; the value in hundredths, further digits rounded to the nearest with halves up.
    public static bool TryGain(string text, out int hundredths) => TryNumber(Strip(text, "dB"), out hundredths);

    // A ReplayGain reference level: a number with "dB" (read as dB SPL) or "LUFS".
    public static bool TryReference(string text, out LevelReference reference)
    {
        ArgumentNullException.ThrowIfNull(text);
        reference = ReplayGainReference;
        ReadOnlySpan<char> trimmed = text.AsSpan().Trim();
        bool isLufs = trimmed.EndsWith("LUFS", StringComparison.OrdinalIgnoreCase);
        if (!isLufs && !trimmed.EndsWith("dB", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!TryNumber(trimmed[..^(isLufs ? 4 : 2)].Trim(), out int value))
        {
            return false;
        }

        reference = new LevelReference(value, isLufs ? "LUFS" : "dB SPL");
        return true;
    }

    // A ReplayGain peak, a fraction of full scale: a number without a minus sign. The result is the fraction; 0 has no level.
    public static bool TryPeak(string text, out double fraction)
    {
        ArgumentNullException.ThrowIfNull(text);
        fraction = 0;
        ReadOnlySpan<char> trimmed = text.AsSpan().Trim();
        if (trimmed.Length > 0 && trimmed[0] == '+')
        {
            trimmed = trimmed[1..];
        }

        long digits = 0;
        int kept = 0;
        int exponent = 0;
        bool point = false;
        bool any = false;
        foreach (char c in trimmed)
        {
            if (c == '.' && !point)
            {
                point = true;
                continue;
            }

            if (c is < '0' or > '9')
            {
                return false;
            }

            any = true;
            if (kept < 15 && (digits != 0 || c != '0' || point))
            {
                digits = (digits * 10) + (c - '0');
                kept++;
                exponent -= point ? 1 : 0;
            }
            else if (!point && (digits != 0 || c != '0'))
            {
                exponent++;
            }
        }

        if (!any || exponent > 6 || digits != 0 && kept + exponent > 7)
        {
            return false;
        }

        double value = digits;
        for (int i = 0; i < exponent; i++)
        {
            value *= 10;
        }

        for (int i = 0; i > exponent; i--)
        {
            value /= 10;
        }

        fraction = value;
        return true;
    }

    // RFC 7845 section 5.2.1: an integer from -32768 to 32767 in at most 6 characters, a leading '+' and leading zeros allowed, nothing else; the value is Q7.8 dB.
    public static bool TryR128(string text, out int q78)
    {
        ArgumentNullException.ThrowIfNull(text);
        q78 = 0;
        if (text.Length is 0 or > 6)
        {
            return false;
        }

        int start = text[0] is '+' or '-' ? 1 : 0;
        if (start == text.Length)
        {
            return false;
        }

        int value = 0;
        for (int i = start; i < text.Length; i++)
        {
            if (text[i] is < '0' or > '9')
            {
                return false;
            }

            value = (value * 10) + (text[i] - '0');
        }

        value = text[0] == '-' ? -value : value;
        if (value is < short.MinValue or > short.MaxValue)
        {
            return false;
        }

        q78 = value;
        return true;
    }

    private static ReadOnlySpan<char> Strip(string text, string unit)
    {
        ArgumentNullException.ThrowIfNull(text);
        ReadOnlySpan<char> trimmed = text.AsSpan().Trim();
        return trimmed.EndsWith(unit, StringComparison.OrdinalIgnoreCase) ? trimmed[..^unit.Length].TrimEnd() : trimmed;
    }

    private static bool TryNumber(ReadOnlySpan<char> text, out int hundredths)
    {
        hundredths = 0;
        bool negative = false;
        if (text.Length > 0 && text[0] is '+' or '-')
        {
            negative = text[0] == '-';
            text = text[1..];
        }

        long whole = 0;
        long fraction = 0;
        int places = 0;
        int third = 0;
        bool rest = false;
        bool point = false;
        bool any = false;
        foreach (char c in text)
        {
            if (c == '.' && !point)
            {
                point = true;
                continue;
            }

            if (c is < '0' or > '9')
            {
                return false;
            }

            any = true;
            int digit = c - '0';
            if (!point)
            {
                whole = (whole * 10) + digit;
                if (whole > MaxWhole)
                {
                    return false;
                }
            }
            else if (places < 2)
            {
                fraction = (fraction * 10) + digit;
                places++;
            }
            else if (places == 2)
            {
                third = digit;
                places++;
            }
            else
            {
                rest |= digit != 0;
            }
        }

        if (!any)
        {
            return false;
        }

        for (int i = Math.Min(places, 2); i < 2; i++)
        {
            fraction *= 10;
        }

        long magnitude = (whole * 100) + fraction;

        // Halves go up: away from zero for a positive value, toward zero for a negative one.
        magnitude += third > 5 || (third == 5 && (rest || !negative)) ? 1 : 0;
        hundredths = (int)(negative ? -magnitude : magnitude);
        return true;
    }
}
