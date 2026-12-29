namespace Encspect.Tests.Support;

// The rule for every decoder (docs/design/damaged-units.md): after damage, a sample is measured again only once it is within MaximumFor LSB of 16 bits of the undamaged decode. Generated noise and the phase of a generated sine that the stream does not code are outside it.
internal static class DamageRule
{
    public const double MaximumLsb = 4;

    // A lossless decoder is exact: what it measures after damage is the undamaged decode's sample, or it is wrong.
    private static readonly HashSet<string> Lossless = ["alac", "flac", "mlp", "monkeys-audio", "mp3hd", "tak", "truehd", "tta", "wavpack", "wma-lossless"];

    public static double MaximumFor(string codec) => Lossless.Contains(codec) ? 0 : MaximumLsb;
}
