namespace Encspect.Core;

// The text forms of what a tag states about gain and loudness, read in one place for the tag and container parsers (docs/design/stated-gain.md, "The routes"): a ReplayGain gain or peak
// (ReplayGain 1.0 and 2.0 specifications), an R128 integer (RFC 7845 section 5.2.1) and the words of Apple's iTunNORM. Numbers are read as decimal digits into integers, never through floating-point parsing.
public static class StatedLevelText
{
    // The reference ReplayGain gains aim at where the tag states none: 89 dB SPL; version 2.0 words it as -18 LUFS.
    public static readonly LevelReference ReplayGainReference = new(8900, "dB SPL");

    // The reference of the R128 tags: -23 LUFS (EBU R 128).
    public static readonly LevelReference R128Reference = new(-2300, "LUFS");

    // Larger than any figure a file states in earnest, so that hundredths fit an int with room to spare.
    private const long MaxWhole = 1_000_000;

    // A ReplayGain value longer than this, the spaces around it and zero characters after it apart, is no readable one.
    private const int MaxValueLength = 1024;

    // What a finding quotes of a value.
    private const int QuotedLength = 40;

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

    // A text cut to at most length characters for a finding's message, with "…" where it was cut; a surrogate pair is not split.
    public static string Quoted(string text, int length)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfLessThan(length, 1);
        if (text.Length <= length)
        {
            return text;
        }

        return text[..(char.IsHighSurrogate(text[length - 1]) ? length - 1 : length)] + "…";
    }

    private const string TrackGainDescription = "The ReplayGain track gain: the level change" + GainMeaning + Claimed;
    private const string AlbumGainDescription = "The ReplayGain album gain: the level change" + GainMeaning + Claimed;
    private const string TrackPeakDescription = "The track's" + PeakMeaning + Claimed;
    private const string AlbumPeakDescription = "The album's" + PeakMeaning + Claimed;

    // The ReplayGain fields of one tag: those of IsReplayGainKey are added in the order they stand, each with its text and its node, and AddTo lists the entries. A field is read as it is added,
    // so every one counts, as an entry, an omitted entry or a field without a readable value, while only as many as a tag may list are held.
    public sealed class ReplayGain(string carrier)
    {
        private readonly List<(StatedQuantity Quantity, int Value, StatedScope Scope, string Field, Func<Node> Node)> _held = [];
        private LevelReference? _reference;
        private int _omitted;
        private string _invalidKey = string.Empty;
        private string _invalidValue = string.Empty;

        public int InvalidCount { get; private set; }

        // The node of the first field without a readable value, where there is one.
        public Func<Node>? InvalidNode { get; private set; }

        public string InvalidMessage => InvalidCount == 1
            ? $"{_invalidKey} holds \"{_invalidValue}\", which is no gain in dB, peak or reference level, so nothing is listed for it."
            : $"{Counts.Number(InvalidCount)} ReplayGain fields hold no gain in dB, peak or reference level, so nothing is listed for them; the first, {_invalidKey}, holds \"{_invalidValue}\".";

        // scope: what a key that names neither the track nor the album applies to (Matroska's REPLAYGAIN_GAIN, whose Tag says it).
        public void Add(string key, string value, Func<Node> node, StatedScope? scope = null)
        {
            ArgumentNullException.ThrowIfNull(key);
            ArgumentNullException.ThrowIfNull(value);
            ArgumentNullException.ThrowIfNull(node);
            string field = key.ToUpperInvariant();
            StatedScope applies = scope ?? (field.Contains("ALBUM", StringComparison.Ordinal) ? StatedScope.Album : StatedScope.Track);

            // A zero character after a value (a terminator some writers store) is not part of it.
            ReadOnlySpan<char> span = value.AsSpan().TrimEnd('\0').Trim();
            string text = span.Length <= MaxValueLength ? span.ToString() : string.Empty;
            bool readable;
            if (field.EndsWith("GAIN", StringComparison.Ordinal))
            {
                readable = TryGain(text, out int gain);
                if (readable)
                {
                    Hold((StatedQuantity.Gain, gain, applies, field, node));
                }
            }
            else if (field.EndsWith("PEAK", StringComparison.Ordinal))
            {
                readable = TryPeak(text, out double fraction);
                if (readable && fraction > 0)
                {
                    Hold((StatedQuantity.Peak, StatedLevel.AmplitudeHundredths(fraction), applies, field, node));
                }
            }
            else
            {
                readable = TryReference(text, out LevelReference read);
                if (readable)
                {
                    _reference ??= read;
                }
            }

            if (!readable && InvalidCount++ == 0)
            {
                (_invalidKey, _invalidValue, InvalidNode) = (field, Quoted(value, QuotedLength), node);
            }
        }

        private void Hold((StatedQuantity Quantity, int Value, StatedScope Scope, string Field, Func<Node> Node) entry)
        {
            if (_held.Count < StatedLevel.MaxPerTag)
            {
                _held.Add(entry);
            }
            else
            {
                _omitted++;
            }
        }

        // The first reference loudness that reads, wherever it stands among the fields, is the reference of all the gains.
        public void AddTo(StatedLevelList into)
        {
            ArgumentNullException.ThrowIfNull(into);
            foreach ((StatedQuantity quantity, int value, StatedScope scope, string field, Func<Node> node) in _held)
            {
                bool isAlbum = scope == StatedScope.Album;
                into.Add(quantity == StatedQuantity.Gain
                    ? StatedLevel.Single(quantity, value, "dB", _reference ?? ReplayGainReference, scope, field, carrier, node(), isAlbum ? AlbumGainDescription : TrackGainDescription)
                    : StatedLevel.Single(quantity, value, "dBFS", null, scope, field, carrier, node(), isAlbum ? AlbumPeakDescription : TrackPeakDescription));
            }

            into.Omit(_omitted);
        }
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

    // Apple's iTunNORM comment: ten hexadecimal words of up to 8 digits, each after a space, with zero characters after the last. Apple publishes no definition of it; the seventh and eighth word are
    // the peak sample of the two channels on a 32768 scale, as Apple's afinfo names them for a file afconvert wrote with Sound Check (docs/design/stated-gain.md, "iTunNORM").
    public static bool TryITunNorm(string text, out ITunNormWords words)
    {
        ArgumentNullException.ThrowIfNull(text);
        words = default;
        var found = new (int Start, int Length, long Value)[ITunNormWords.Count];
        int count = 0;
        int end = text.Length;
        while (end > 0 && text[end - 1] is '\0' or ' ')
        {
            end--;
        }

        for (int i = 0; i < end;)
        {
            if (text[i] == ' ')
            {
                i++;
                continue;
            }

            int start = i;
            long value = 0;
            while (i < end && text[i] != ' ')
            {
                char c = text[i++];
                int digit = c is >= '0' and <= '9' ? c - '0' : c is >= 'A' and <= 'F' ? c - 'A' + 10 : c is >= 'a' and <= 'f' ? c - 'a' + 10 : -1;
                if (digit < 0 || i - start > 8)
                {
                    return false;
                }

                value = (value << 4) | (uint)digit;
            }

            if (count == ITunNormWords.Count)
            {
                return false;
            }

            found[count++] = (start, i - start, value);
        }

        if (count != ITunNormWords.Count)
        {
            return false;
        }

        words = new ITunNormWords(found);
        return true;
    }

    // The ten words with their place in the text (character index and count) and value.
    public readonly struct ITunNormWords((int Start, int Length, long Value)[] words)
    {
        public const int Count = 10;

        public (int Start, int Length, long Value) this[int index] => words[index];

        // The index of the higher of the two peak words (the left channel's where they are equal), or null where both are 0: a peak of 0 has no level.
        public int? PeakWord
        {
            get
            {
                int index = words[7].Value > words[6].Value ? 7 : 6;
                return words[index].Value > 0 ? index : null;
            }
        }
    }

    // The node name, value and description of each word, shared by the parsers that show them. The names are those Apple's afinfo gives the same figures ("sc ave perceived power coeff", "sc max
    // perceived power coeff", "sc max perceived power msec", "sc peak amplitude", "sc peak amplitude msec"), which it prints for a file afconvert wrote with Sound Check.
    public static string ITunNormWordName(int index) => ITunNormWordNames[index];

    public static NodeValue ITunNormWordValue(int index, long number) => index is 4 or 5 or 8 or 9 ? NodeValue.Integer(number, "ms") : NodeValue.Integer(number);

    public static string ITunNormWordDescription(int index) => (index / 2) switch
    {
        0 => ITunNormAveragePower,
        1 => ITunNormMaximumPower,
        2 => ITunNormMaximumPowerTime,
        3 => ITunNormPeakWord,
        _ => ITunNormPeakTime,
    };

    private static readonly string[] ITunNormWordNames =
    [
        "Average Perceived Power Coefficient, Left", "Average Perceived Power Coefficient, Right",
        "Maximum Perceived Power Coefficient, Left", "Maximum Perceived Power Coefficient, Right",
        "Maximum Perceived Power Time, Left", "Maximum Perceived Power Time, Right",
        "Peak Amplitude, Left", "Peak Amplitude, Right",
        "Peak Amplitude Time, Left", "Peak Amplitude Time, Right",
    ];

    private const string ITunNormNamed = " Apple publishes no definition of iTunNORM; the name is written out from what Apple's afinfo prints for this pair of figures, and left and right is how this project reads their order.";
    private const string ITunNormAveragePower = "A coefficient of the average perceived power of one channel." + ITunNormNamed + " How it maps to a level or a gain is not stated.";
    private const string ITunNormMaximumPower = "A coefficient of the maximum perceived power of one channel." + ITunNormNamed + " How it maps to a level or a gain is not stated.";
    private const string ITunNormMaximumPowerTime = "Where in the audio the maximum perceived power of one channel lies, in milliseconds." + ITunNormNamed;
    private const string ITunNormPeakWord = "The peak sample of one channel on a scale where full scale is 32768." + ITunNormNamed;
    private const string ITunNormPeakTime = "Where in the audio the peak of one channel lies, in milliseconds." + ITunNormNamed;
    private const string ITunNormPeakDescription = "The higher of the two channel peaks of iTunNORM, in dB relative to full scale (32768). Apple publishes no definition of iTunNORM, and it does not say whether the peak is a sample or a true peak. Written by whoever wrote the file, not checked here.";

    // The entry of iTunNORM's peak, for the node of the higher peak word; call it only where PeakWord is set.
    public static StatedLevel ITunNormPeak(ITunNormWords words, string carrier, Node source)
    {
        int peak = words.PeakWord ?? throw new ArgumentException("The words state no peak.", nameof(words));
        return StatedLevel.Single(StatedQuantity.Peak, StatedLevel.AmplitudeHundredths(words[peak].Value / 32768.0), "dBFS", null, null, "iTunNORM", carrier, source, ITunNormPeakDescription);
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
