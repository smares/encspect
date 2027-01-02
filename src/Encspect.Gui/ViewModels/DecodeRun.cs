namespace Encspect.Gui.ViewModels;

// Where a file of a decoding run stands: waiting for Continue, queued or being decoded, or done with.
internal enum DecodeStand
{
    Held,
    Active,
    Done,
}

// The files of a decoding run and where each stands. The progress bar, the count and the time left are all read from here, and only
// Change touches the sums, so they cannot drift from the files. A file counts with the seconds of audio it had when it joined; one
// without a duration still counts for something, so the bar moves.
internal sealed class DecodeRun
{
    private readonly Dictionary<FileRow, (DecodeStand Stand, double Seconds)> _files = [];
    private readonly int[] _counts = new int[3];
    private readonly double[] _seconds = new double[3];

    public int Total => _files.Count;

    public double TotalSeconds => _seconds[0] + _seconds[1] + _seconds[2];

    public int Count(DecodeStand stand) => _counts[(int)stand];

    public double Seconds(DecodeStand stand) => _seconds[(int)stand];

    public bool Contains(FileRow row) => _files.ContainsKey(row);

    public IEnumerable<FileRow> In(DecodeStand stand) => _files.Where(f => f.Value.Stand == stand).Select(f => f.Key);

    // Puts the file into the run or moves it; gives the seconds it counts with.
    public double Set(FileRow row, DecodeStand stand)
    {
        double seconds = _files.TryGetValue(row, out (DecodeStand Stand, double Seconds) file) ? file.Seconds : Math.Max(1, row.Duration ?? 0);
        Change(row, (stand, seconds));
        return seconds;
    }

    public void Remove(FileRow row) => Change(row, null);

    public void Clear()
    {
        _files.Clear();
        Array.Clear(_counts);
        Array.Clear(_seconds);
    }

    private void Change(FileRow row, (DecodeStand Stand, double Seconds)? now)
    {
        if (_files.Remove(row, out (DecodeStand Stand, double Seconds) before))
        {
            int stand = (int)before.Stand;
            _counts[stand]--;

            // A stand left empty has no seconds, however the sum rounded.
            _seconds[stand] = _counts[stand] == 0 ? 0 : _seconds[stand] - before.Seconds;
        }

        if (now is { } file)
        {
            _files.Add(row, file);
            _counts[(int)file.Stand]++;
            _seconds[(int)file.Stand] += file.Seconds;
        }
    }
}
