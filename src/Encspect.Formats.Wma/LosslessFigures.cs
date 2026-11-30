using Encspect.Core;

namespace Encspect.Formats.Wma;

// The series over the valid frames of a Lossless stream that come from the codes the walk reads: the share of escape-coded residuals. A value for each frame at its offset, recorded while
// the frames are read and made into a series at the end, anchored to the statistics node of the same figure.
internal sealed class LosslessFigures
{
    private ChunkedList<(int Frame, int Tenths)> _escapes = new();

    // One valid frame: its residual codes and how many of them took an escape.
    public void Add(int frame, long residuals, long escapes)
    {
        if (residuals > 0)
        {
            long quotient = Math.DivRem(1000 * escapes, residuals, out long rest);
            _escapes.Add((frame, (int)(rest * 2 > residuals || (rest * 2 == residuals && quotient % 2 != 0) ? quotient + 1 : quotient)));
        }
    }

    public void AddTo(List<Series> series, IReadOnlyList<double> frameOffsets, Node statistics, CancellationToken cancellation)
    {
        if (_escapes.Count > 0 && statistics.Children.FirstOrDefault(c => c.Name == "Escape-Coded Residuals") is { } node)
        {
            var x = new double[_escapes.Count];
            var values = new double[_escapes.Count];
            for (int i = 0; i < x.Length; i++)
            {
                if (i % 4096 == 0)
                {
                    cancellation.ThrowIfCancellationRequested();
                }

                x[i] = frameOffsets[_escapes[i].Frame];
                values[i] = _escapes[i].Tenths / 10.0;
            }

            series.Add(new Series("Escape-Coded Residuals", "%", SeriesAxis.FrameOffset, x, values, node) { Description = LosslessExplain.EscapesSeries, Quantity = "Escape-Coded Residuals" });
        }

        _escapes = new();
    }
}
