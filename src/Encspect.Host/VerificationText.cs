using Encspect.Core;

namespace Encspect.Host;

// How a stream's verification reads in the text output and in the front ends: "yes (the decoded audio matches the stored checksums; frame CRC-16 40 of 40, STREAMINFO MD5
// 1 of 1)", "no (STREAMINFO MD5 1 of 1 differ)" or "unknown (STREAMINFO MD5 not compared: decoding was not asked for)".
// A "yes" starts with what it rests on ("the decoded audio matches the stored checksums", or for checksums over coded data "the coded data matches the stored checksums"). A stream checked with its correction file starts with "with correction file", as a lossy one with "lossy stream". "n of m" is the values compared of the values stored; a failed checksum reads "n of m differ", the differing values of
// those compared.
public static class VerificationText
{
    // The text after "Verified: ".
    public static string Describe(StreamVerification verification)
    {
        ArgumentNullException.ThrowIfNull(verification);

        string verdict = verification.IsVerified switch { true => "yes", false => "no", null => "unknown" };
        string details = Details(verification);
        return details.Length == 0 ? verdict : $"{verdict} ({details})";
    }

    // What the verdict rests on, without the verdict: the checksums compared, or why they were not.
    public static string Details(StreamVerification verification)
    {
        ArgumentNullException.ThrowIfNull(verification);

        var parts = new List<string>();
        string? lead = verification.IsVerified == true && verification.IsLossy ? "lossy stream" : verification.IsCorrected ? "with correction file" : null;

        bool anyProblem = false;
        foreach (ChecksumTally tally in verification.Checksums.Where(t => t.Stored > 0))
        {
            if (tally.Failed > 0)
            {
                parts.Add($"{tally.Name} {Counts.Number(tally.Failed)} of {Counts.Number(tally.Checked)} differ");
            }
            else if (tally.NotChecked > 0)
            {
                anyProblem = true;
                string reason = tally.Covers == ChecksumCoverage.DecodedAudio ? $": {tally.NotComparedReason ?? Reason(verification, tally)}" : string.Empty;
                parts.Add(tally.Checked == 0 ? $"{tally.Name} not compared{reason}" : $"{tally.Name} {Counts.Number(tally.Checked)} of {Counts.Number(tally.Stored)} compared{reason}");
            }
            else
            {
                parts.Add($"{tally.Name} {Counts.Number(tally.Checked)} of {Counts.Number(tally.Stored)}");
            }
        }

        if (verification.IsVerified is null && !anyProblem && verification.Checksums.All(t => t.Failed == 0))
        {
            string? why = verification.Checksums.Select(t => t.PartialReason).FirstOrDefault(r => r is not null);
            string uncovered = why is null ? "no checksum that was compared covers all of the audio" : $"no checksum that was compared covers all of the audio: {why}";
            parts.Add(verification.Checksums.Any(t => t.Stored > 0) ? uncovered : "the stream stores no checksum");
        }

        // What a "yes" rests on, from the checksums that were compared and cover all of the audio: it vouches for the audio they cover and for nothing about where it came from.
        string? basis = verification.IsVerified != true ? null
            : verification.Checksums.Any(t => t.CoversAllAudio && t.Checked > 0 && t.Covers == ChecksumCoverage.DecodedAudio) ? "the decoded audio matches the stored checksums"
            : "the coded data matches the stored checksums";
        string[] leading = [.. new[] { basis, lead }.OfType<string>()];
        return leading.Length == 0 ? string.Join(", ", parts) : parts.Count == 0 ? string.Join("; ", leading) : $"{string.Join("; ", leading)}; {string.Join(", ", parts)}";
    }

    private static string Reason(StreamVerification verification, ChecksumTally tally) =>
        verification is { Decoding: DecodeStatus.Decoded, IsLossy: true } && tally.Checked == 0
        && verification.Checksums.Where(t => t.Stored > 0 && t.Covers == ChecksumCoverage.DecodedAudio && t != tally).All(t => t.NotChecked == 0)
            ? "the stream decodes to lossy audio, and the checksum is of the lossless audio"
            : verification is { Decoding: DecodeStatus.Decoded, IsCorrected: true } && tally.Covers == ChecksumCoverage.DecodedAudio
                ? "a block was decoded without its correction block, or the decoded stream is incomplete: a frame was not decoded, a frame is missing, or the samples differ from the stated count"
                : Reason(verification.Decoding);

    private static string Reason(DecodeStatus status) => status switch
    {
        DecodeStatus.NotRequested => "decoding was not asked for",
        DecodeStatus.NoDecoder => "no decoder handles this coding",
        DecodeStatus.NotPossible => "the stream cannot be decoded",
        DecodeStatus.Stopped => "decoding was stopped",
        DecodeStatus.Failed => "the decoder failed",
        _ => "the decoded stream is incomplete: a frame was not decoded, a frame is missing, or the samples differ from the stated count",
    };
}
