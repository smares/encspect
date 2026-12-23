namespace Encspect.Formats.Aac.Decoding;

// What the upmix still lacks after a loss. It ends where all of these have: a frame that codes its parameters across frequency and the unit after it (matrices are interpolated from the
// ones before), the slots of the tail of the decorrelator and the filter banks, and with smoothing on the smoothed matrices' memory of the unknown ones. With no such frame it lasts.
internal struct MpsTrust
{
    // Time slots after a loss until the tail of the decorrelator and the filter banks is gone. Measured on libxaac's streams with one unit lost: up to 290 LSB of 16 bits are left after 128 slots
    // (the decorrelator alone is at -34 dB), 11 after 256, 6 after 320.
    public const int SettleSlots = 320;

    // The part of the unknown state of the parameter smoothing that may be left for the matrices to count as rebuilt.
    private const float Residue = 0.01f;

    private bool _isLost;
    private bool _isParameterLost;
    private int _slots;
    private int _after;

    public readonly bool IsParameterLost => _isParameterLost;

    // The smoothed matrices of the upmix hold what was lost from here on.
    public void Lose(UsacMpsDecoder mps)
    {
        mps.Distrust();
        _isLost = true;
        _isParameterLost = true;
        _slots = SettleSlots;
    }

    // Before the unit's upmix; data is empty where the unit has none.
    public void Read(ReadOnlySpan<int> data)
    {
        if (_isParameterLost && !data.IsEmpty && UsacMpsDecoder.CodesAcrossFrequency(data))
        {
            _isParameterLost = false;
            _after = 2;
        }
    }

    // After the unit's upmix: whether the unit is still affected.
    public bool Step(int timeSlots, UsacMpsDecoder mps)
    {
        if (!_isLost)
        {
            return false;
        }

        _isLost = _isParameterLost || _slots > 0 || _after > 0 || mps.SmoothingResidue >= Residue;
        _slots = Math.Max(0, _slots - timeSlots);
        _after = Math.Max(0, _after - 1);
        return _isLost;
    }
}
