namespace Encspect.Formats.Aac.Decoding;

// Whether the header in force, of SBR or of parametric stereo, is one that a unit which passed its checksum stated. The parser keeps a header until the stream states one again, so a header
// read from a unit that failed would stay in force, and every unit after it would be read or rebuilt with it (docs/design/damaged-units.md).
internal sealed class HeaderTrust
{
    private readonly int[] _trusted = new int[16];
    private bool _hasTrusted;
    private bool _isDoubtful;

    // values: the header's fields as the unit's record holds them, empty where it holds none; restates: the unit states the header itself. True while the header in force is in doubt.
    public bool Read(ReadOnlySpan<int> values, bool restates, bool failsChecksum)
    {
        if (failsChecksum)
        {
            // Before any trusted header there is nothing to compare with: only a header stated again clears the doubt.
            _isDoubtful |= restates && !_hasTrusted;
            return _isDoubtful;
        }

        if (values.IsEmpty)
        {
            if (restates)
            {
                (_hasTrusted, _isDoubtful) = (false, false);
            }

            return _isDoubtful;
        }

        _isDoubtful = !restates && (_hasTrusted ? !values.SequenceEqual(_trusted.AsSpan(0, values.Length)) : _isDoubtful);
        if (!_isDoubtful)
        {
            values.CopyTo(_trusted);
            _hasTrusted = true;
        }

        return _isDoubtful;
    }
}
