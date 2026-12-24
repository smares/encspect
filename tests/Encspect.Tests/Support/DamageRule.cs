namespace Encspect.Tests.Support;

// The rule for every lossy decoder (docs/design/damaged-units.md): after damage, a sample is measured again only once it is within this many LSB of 16 bits of the undamaged decode.
internal static class DamageRule
{
    public const double MaximumLsb = 4;
}
