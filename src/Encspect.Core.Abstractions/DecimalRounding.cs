namespace Encspect.Core;

// Rounding to decimals by scaling, rounding to a whole number and dividing, as Math.Round with a number of
// decimals did up to .NET 10. A figure that is a tie in decimal, such as 0.15, is then rounded by the rule named:
// since .NET 11, Math.Round goes by the double's exact value, just above or below the tie, so by the error of the
// figure's binary form. Math.Round with a number of decimals is used nowhere else (DecimalRoundingTests).
public static class DecimalRounding
{
    public static double Round(double value, int decimals, MidpointRounding mode = MidpointRounding.ToEven)
    {
        // From 1e16 on a double has no decimals, and scaling could move it; NaN and infinity stay too.
        if (!(Math.Abs(value) < 1e16))
        {
            return value;
        }

        double scale = 1;
        for (int i = 0; i < decimals; i++)
        {
            scale *= 10;
        }

        return Math.Round(value * scale, mode) / scale;
    }
}
