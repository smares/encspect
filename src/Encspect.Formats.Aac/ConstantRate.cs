namespace Encspect.Formats.Aac;

// Whether the access units' sizes fit a constant rate: some mean number of bits per unit m, at most the decoder's input buffer B (ISO/IEC 14496-3 4.5.3.1, 6,144 bits
// for each single channel element and twice that for a channel pair), lets the bit reservoir of 4.5.3.2 (state += m - length, between 0 and B - m) run through all units
// from some state. With C the bits before each unit that is range(C_i - i*m) <= B - m, a convex piecewise linear function of m. Its minimum is found exactly, in integers:
// each pass over the units gives the line under the function at one m, and the next m is where the two lines on either side of the minimum meet.
internal static class ConstantRate
{
    // More passes than the minimum's line needs; past it the answer is that no rate fits.
    private const int MaxPasses = 200;

    public static bool Fits(int units, Func<int, long> bits, long buffer, CancellationToken cancellation)
    {
        // At m = p / q: the function times q, and the line a - k*m it lies on there.
        (Int128 Value, long A, long K) At(long p, long q)
        {
            cancellation.ThrowIfCancellationRequested();
            long sum = 0;
            Int128 most = 0;
            Int128 least = 0;
            long mostSum = 0;
            long leastSum = 0;
            int mostAt = 0;
            int leastAt = 0;
            for (int i = 1; i <= units; i++)
            {
                if ((i & 4095) == 0)
                {
                    cancellation.ThrowIfCancellationRequested();
                }

                sum += bits(i - 1);
                Int128 deviation = ((Int128)sum * q) - ((Int128)i * p);
                if (deviation > most)
                {
                    (most, mostSum, mostAt) = (deviation, sum, i);
                }

                if (deviation < least)
                {
                    (least, leastSum, leastAt) = (deviation, sum, i);
                }
            }

            return (most - least + p - ((Int128)buffer * q), mostSum - leastSum - buffer, mostAt - leastAt - 1);
        }

        (Int128 value, long leftA, long leftK) = At(0, 1);
        if (value <= 0)
        {
            return true;
        }

        if (leftK <= 0)
        {
            return false;
        }

        (value, long rightA, long rightK) = At(buffer, 1);
        if (value <= 0)
        {
            return true;
        }

        if (rightK >= 0)
        {
            return false;
        }

        for (int pass = 0; pass < MaxPasses; pass++)
        {
            long p = leftA - rightA;
            long q = leftK - rightK;
            (value, long a, long k) = At(p, q);
            if (value <= 0)
            {
                return true;
            }

            // The function is no lower than the two lines anywhere: where it meets them, this is its minimum.
            if (k == 0 || value == ((Int128)leftA * q) - ((Int128)leftK * p))
            {
                return false;
            }

            if (k > 0)
            {
                (leftA, leftK) = (a, k);
            }
            else
            {
                (rightA, rightK) = (a, k);
            }
        }

        return false;
    }
}
