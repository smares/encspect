namespace Encspect.Formats.Aac.Decoding;

// What the upmix (low delay MPEG Surround of ELD v2, MPEG Surround of xHE-AAC) still lacks after a loss. It ends where all of these have: a frame that codes its parameters across frequency and the unit after it (matrices are interpolated from the
// ones before), the slots of the tail of the decorrelator and the filter banks, and with smoothing on the smoothed matrices' memory of the unknown ones (without it, up to 3,390 LSB were left in xHE-AAC's conformance streams; the slots cover
// their temporal shaping too). With no such frame it lasts. While SBR behind the core has not settled, the decorrelator is fed a wrong high band, so the slots count only from then on
// (5.4 LSB on er_eld_ldmps_24khz unit 42 and 13.4 on xhe-fdk-lead-24k unit 8 otherwise).
internal struct MpsTrust
{
    // Time slots after a loss until the tail of the decorrelator and the filter banks is gone. The decorrelators' coefficients give the tail: USAC's (pole 0.900) is at -285 dB after 320 slots;
    // low delay MPEG Surround's (pole 0.975) is at -79 dB after 320 and -93 dB after 384. Measured on libxaac's ELD v2 streams with one unit lost: up to 290 LSB of 16 bits are left after 128 slots,
    // 14 after 320 (xaac-eld-v2-decorr-1), 1.7 after 384.
    public const int SettleSlots = 320;
    public const int LowDelaySettleSlots = 384;

    // Time slots from the frame that states the parameters until the held energies of subband-domain temporal processing are those of its matrices. Measured on ISO's
    // Mps_2_c3_fr1_Sc1_Tse1 with one unit lost: 54 LSB are left after 64 slots.
    public const int ShapingSlots = 160;

    // The part of the unknown state of the parameter smoothing that may be left for the matrices to count as rebuilt.
    private const float Residue = 1f / 8192;

    // The same of the smoothed phases, which the upmix's phase rotation follows: they are restated by a frame that does not smooth them, and else decay by the distance of the parameter sets.
    private const float PhaseResidue = 1f / 32768;

    private bool _isLost;
    private bool _hasLost;
    private bool _isParameterLost;
    private int _tail;
    private int _slots;
    private int _after;

    // The smoothed matrices of the upmix hold what was lost from here on.
    public void Lose(UsacMpsDecoder mps)
    {
        mps.Distrust();
        _isLost = true;
        _isParameterLost = true;
        _tail = mps.IsLowDelay ? LowDelaySettleSlots : SettleSlots;
        _slots = _tail;
    }

    // Before the unit's upmix; data is empty where the unit has none. While the parameters are unknown, so is what is smoothed from them.
    public void Read(ReadOnlySpan<int> data, UsacMpsDecoder mps)
    {
        if (_isParameterLost && !data.IsEmpty && UsacMpsDecoder.CodesAcrossFrequency(data))
        {
            _isParameterLost = false;
            _after = 2;
            _slots = mps.HasSubbandShaping ? Math.Max(_slots, ShapingSlots) : _slots;
            // The low delay decorrelator was fed through wrong matrices until this frame, so its tail counts from here (11.8 LSB without it on er_eld_ldmps_22khz, parameters 28 units late).
            _slots = mps.IsLowDelay ? Math.Max(_slots, LowDelaySettleSlots) : _slots;
        }

        if (_isParameterLost)
        {
            mps.Distrust();
        }
    }

    // After the unit's upmix: whether the unit is still affected.
    public bool Step(int timeSlots, UsacMpsDecoder mps, bool isSbrSettling)
    {
        _hasLost |= _isLost;
        if (!_isLost && !(_hasLost && mps.PhasesDiffer))
        {
            return false;
        }


        _isLost = _isParameterLost || _slots > 0 || _after > 0 || mps.SmoothingResidue >= Residue || mps.PhaseResidue >= PhaseResidue || mps.PhasesDiffer;
        _slots = isSbrSettling ? Math.Max(_slots, _tail) : Math.Max(0, _slots - timeSlots);
        _after = Math.Max(0, _after - 1);
        return _isLost;
    }
}
