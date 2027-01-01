using System.Globalization;
namespace Encspect.Core;

// The software whose output formats the project has seen, to tell a writer claim that cannot be true of the format it stands in
// (an APEv2 Encoder item that names LAME on a WavPack stream). A row is added only where the project's own fixtures, which real
// tools wrote, show what the tool writes; software not listed raises nothing, and neither does software that writes many
// formats (FFmpeg and its libavformat, GPAC and MP4Box), which is left out on purpose.
public static class KnownWriters
{
    // The kinds of stream the rows name; a parser passes the one its stream is.
    public const string MpegAudio = "mpeg-audio";
    public const string Aac = "aac";
    public const string Usac = "usac";
    public const string Opus = "opus";
    public const string Vorbis = "vorbis";
    public const string Speex = "speex";
    public const string WavPack = "wavpack";
    public const string Flac = "flac";

    // Kinds no listed software writes yet; a listed writer on one of them is the case the table exists for.
    public const string Musepack = "musepack";
    public const string Ac3 = "ac3";
    public const string Dts = "dts";
    public const string WindowsMedia = "wma";
    public const string Tta = "tta";
    public const string Alac = "alac";
    public const string TrueHd = "truehd";

    private static readonly Dictionary<string, (string Kind, string Label)> Rows = new(StringComparer.OrdinalIgnoreCase)
    {
        // LAME 3.100: the external-lame-* fixtures (make_external_mpeg_fixtures.py), Layer III only.
        ["LAME"] = (MpegAudio, "MPEG audio"),
        // FAAC 1.30 to 3.2 (faac_tool.py, make_external_aac_fixtures.py): AAC in ADTS and MP4, and from 3.2 Extended HE-AAC too (IsFaacBeforeUsac).
        ["faac"] = (Aac, "AAC"),
        // fdkaac 1.0.0 with libfdk-aac 2.0.2 (fdk_tool.py, make_external_aac_fixtures.py): AAC in ADTS and MP4.
        ["fdkaac"] = (Aac, "AAC"),
        // exhale 1.2.2 (exhale_tool.py, make_external_aac_fixtures.py): Extended HE-AAC (USAC) in MP4.
        ["exhale"] = (Usac, "Extended HE-AAC (USAC)"),
        // opusenc 0.2 (make_external_vorbis_opus_fixtures.py): Ogg Opus.
        ["opusenc"] = (Opus, "Opus"),
        // oggenc 1.4.2 (make_external_vorbis_opus_fixtures.py): Ogg Vorbis.
        ["oggenc"] = (Vorbis, "Vorbis"),
        // speexenc 1.2.1 (make_external_ogg_fixtures.py): Ogg Speex.
        ["speexenc"] = (Speex, "Speex"),
        // wavpack 5.6.0 (make_external_wavpack_fixtures.py): WavPack.
        ["wavpack"] = (WavPack, "WavPack"),
        // flac 1.4.3 (make_external_flac_fixtures.py): native FLAC and Ogg FLAC.
        ["flac"] = (Flac, "FLAC"),
    };

    // FAAC 3.2 added an Extended HE-AAC encoder (its release notes), so a text that names FAAC contradicts Extended HE-AAC only when it states an earlier version. rest is the text
    // after "faac": the version is the first run of digits and dots after an optional ".exe", white space and "v"; a lone major number counts as its ".0".
    private static bool IsFaacBeforeUsac(ReadOnlySpan<char> rest)
    {
        if (rest.StartsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            rest = rest[4..];
        }

        rest = rest.TrimStart();
        if (rest.StartsWith("v", StringComparison.OrdinalIgnoreCase))
        {
            rest = rest[1..];
        }

        int end = rest.IndexOfAnyExcept("0123456789.");
        ReadOnlySpan<char> digits = (end < 0 ? rest : rest[..end]).TrimEnd('.');
        int dot = digits.IndexOf('.');
        if (!int.TryParse(dot < 0 ? digits : digits[..dot], NumberStyles.None, CultureInfo.InvariantCulture, out int major))
        {
            return false;
        }

        ReadOnlySpan<char> after = dot < 0 ? default : digits[(dot + 1)..];
        int next = after.IndexOf('.');
        int minor = int.TryParse(next < 0 ? after : after[..next], NumberStyles.None, CultureInfo.InvariantCulture, out int value) ? value : 0;
        return major < 3 || (major == 3 && minor < 2);
    }

    // What the software named by a writer's text writes, as a label such as "MPEG audio", when it is listed and writes another kind
    // of stream than kind; null when the text names software that is not listed or writes that kind. A row matches only a text that
    // starts with the software's name, optionally followed by ".exe", and then white space, a digit (its version, as in "LAME3.100")
    // or the end of the text. So "opusenc.exe 0.2" counts, while "opusenc.executor", "FAAC-based tool", "exhale_wrapper", "Lame-o-matic"
    // and "foobar2000 (LAME 3.100)" name no listed software. "LAME-3.100" (a hyphen before the version) is left unlisted on purpose:
    // "Lame-o-matic" shows that a hyphen alone says nothing.
    public static string? WritesInstead(string writerText, string kind)
    {
        ArgumentNullException.ThrowIfNull(writerText);

        string text = writerText.TrimStart();
        foreach ((string name, (string rowKind, string label)) in Rows)
        {
            if (text.StartsWith(name, StringComparison.OrdinalIgnoreCase) && EndsName(text.AsSpan(name.Length)))
            {
                return rowKind != kind && (kind != Usac || name != "faac" || IsFaacBeforeUsac(text.AsSpan(name.Length))) ? label : null;
            }
        }

        return null;
    }

    private static bool EndsName(ReadOnlySpan<char> rest)
    {
        if (rest.StartsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            rest = rest[4..];
        }

        return rest.IsEmpty || char.IsWhiteSpace(rest[0]) || char.IsAsciiDigit(rest[0]);
    }
}
