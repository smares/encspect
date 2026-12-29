using Encspect.Core;
using Encspect.Formats.MpegAudio.Mp3Hd;

namespace Encspect.Formats.MpegAudio;

public sealed partial class MpegAudioParser
{
    // The lossless frames as they are read, and where the reading finds its place again (docs/design/mp3hd.md, "Finding the place again"): there is no sync word,
    // so only the frame access table tells where every g-th frame starts.
    private sealed class Mp3HdReading
    {
        private readonly TagPayload _payload;
        private readonly Mp3HdMp3Frames _mp3;
        private readonly Mp3HdStream _result;
        private readonly long _start;
        private readonly long _end;
        private readonly long _framesPerEntry;
        // No lossless frame is made up past this number, whatever a table says.
        private readonly long _maxFrames;

        private bool _isTrusted = true;

        // A frame since the last known place has a check that fails or says nothing, which a zeroed frame's does.
        private bool _isSuspect;

        // The frame at the last known place that agreed. Where the reading turns out to have lost its place, everything from there on is lost: a frame that
        // shifted the ones after it may have passed its own check by chance.
        private int _placeFrom;
        private long _comparedAtPlace;
        private long _heldAtPlace;

        public long Compared;
        public long Held;

        // Those of them in frames that are lost.
        private long _comparedLost;
        private long _heldLost;

        // Entry j is the sum of the sizes of g frames of the list 0, frame 0, frame 1, ..., so the first j entries give where frame gj-1 starts.
        private readonly long[] _places;

        public Mp3HdReading(TagPayload payload, Mp3HdData data, Mp3HdMp3Frames mp3, Mp3HdStream result, long end)
        {
            _payload = payload;
            _mp3 = mp3;
            _result = result;
            _start = data.FrameDataStart;
            _end = end;
            _maxFrames = mp3.Count - 1 + MaxGranulesPastMp3;
            FrameAccessTable? table = data.Table;
            _framesPerEntry = table?.FramesPerEntry ?? 0;
            _places = new long[table is null || _framesPerEntry <= 0 ? 0 : table.LosslessEntries.Count];
            long sum = 0;
            for (int i = 0; i < _places.Length; i++)
            {
                sum += table!.LosslessEntries[i];
                _places[i] = sum;
            }
        }

        public long Granules { get; private set; }

        public List<(int From, int To)> Lost { get; } = [];

        // The table's entry, from 0, that gives where frame index starts, and that place in bytes from the first frame. Null where none does.
        public (long Entry, long Place)? PlaceOf(int index)
        {
            if (_places.Length == 0 || (index + 1) % _framesPerEntry != 0)
            {
                return null;
            }

            long entry = ((index + 1) / _framesPerEntry) - 1;
            return entry < _places.Length ? (entry, _places[entry]) : null;
        }

        // The first entry of the table that does not fit the frames read.
        public (long Entry, int Index, long Sum, long Relative)? TableMismatch { get; private set; }

        // Frame index starts relative bytes from the first frame.
        public void CheckGroup(int index, long relative)
        {
            if (TableMismatch is null && PlaceOf(index) is var (entry, sum) && sum != relative)
            {
                TableMismatch = (entry, index, sum, relative);
            }
        }

        // Before frame index is read at position.
        public void CheckPlace(ref long position, int index)
        {
            if (PlaceOf(index) is not var (_, place))
            {
                return;
            }

            long expected = _start + place;
            if (position == expected)
            {
                _isSuspect = false;
                (_placeFrom, _comparedAtPlace, _heldAtPlace) = (index, Compared, Held);
            }
            // Frames of the wrong lengths are damaged where one of them is suspect, else the table is taken to be wrong.
            else if (_isSuspect && _isTrusted && expected < _end && expected > _result.Frames[_placeFrom].Position && index <= _maxFrames)
            {
                Lose(index, position, expected);
                position = expected;
            }
            else
            {
                _isTrusted = false;
            }
        }

        public void Add(in Mp3HdFrame frame)
        {
            _isSuspect |= frame.HasCheck(Mp3HdCheck.Fails) || frame.HasCheck(Mp3HdCheck.Unchecked);
            _result.Places.Add(Mp3HdPlace.Of(_payload, frame));
            _result.Frames.Add(frame);
            Granules += frame.Granules;
        }

        // Frame index cannot be read: go on at the next known place. False where there is none.
        public bool TrySkip(ref long position, int index)
        {
            if (_isTrusted && _places.Length > 0)
            {
                // The first entry whose frame lies past this one.
                for (long entry = (index + 1) / _framesPerEntry; entry < _places.Length; entry++)
                {
                    long target = ((entry + 1) * _framesPerEntry) - 1;
                    long expected = _start + _places[entry];
                    if (target > index && expected > position && expected < _end && target <= _maxFrames)
                    {
                        Lose((int)target, position, expected);
                        position = expected;
                        return true;
                    }
                }
            }

            Lose(_result.Frames.Count, position, position);
            return false;
        }

        // Whether most checks that could be compared hold, those of lost frames left out unless no other is there. Null where none could.
        public bool? IsMostlyHeld
        {
            get
            {
                (long compared, long held) = Compared > _comparedLost ? (Compared - _comparedLost, Held - _heldLost) : (Compared, Held);
                return compared > 0 ? held * 2 > compared : null;
            }
        }

        // The checks of the frames that are not lost.
        public (long Compared, long Held) Checks => (Compared - _comparedLost, Held - _heldLost);

        // At the end of the reading the end of the data is the only known place left: where the reading does not end there, the stretch past the last place that
        // agreed is lost. So it is where frames are missing and one of the stretch is suspect: a frame read too long took others with it.
        public void Finish(long position, bool isMissing)
        {
            if (position != _end || (isMissing && _isSuspect))
            {
                Lose(_result.Frames.Count, position, position);
            }
        }

        // The frames from the last known place that agreed to to - 1 are lost; the reading would be at position, and goes on at next.
        private void Lose(int to, long position, long next)
        {
            int from = _placeFrom;
            (_comparedLost, _heldLost) = (_comparedLost + Compared - _comparedAtPlace, _heldLost + Held - _heldAtPlace);

            // Damage that begins in the last bytes of the frame before may leave it readable, but not with both its checks.
            if (from > 0 && from <= _result.Frames.Count && !_result.Frames[from - 1].IsLost && _result.Frames[from - 1].HasCheck(Mp3HdCheck.Unchecked))
            {
                Mp3HdFrame before = _result.Frames[--from];
                for (int g = 0; g < before.Granules; g++)
                {
                    _comparedLost += before.Granule(g).Check == Mp3HdCheck.Holds ? 1 : 0;
                    _heldLost += before.Granule(g).Check == Mp3HdCheck.Holds ? 1 : 0;
                }
            }

            _isSuspect = false;
            (_placeFrom, _comparedAtPlace, _heldAtPlace) = (to, Compared, Held);
            if (to <= from)
            {
                return;
            }

            long first = from < _result.Frames.Count ? _result.Frames[from].Position : position;
            long last = Math.Min(Math.Max(next, first + 1), _end) - 1;
            long at = _payload.RangesOf(Math.Min(first, _end - 1), 1)[0].Offset;
            long atLast = _payload.RangesOf(Math.Max(Math.Min(first, _end - 1), last), 1)[0].Offset;
            var place = new Mp3HdPlace(at, at, atLast, at, at, atLast);
            for (int i = from; i < to; i++)
            {
                var lost = new Mp3HdFrame(i == from ? first : next, i == from ? (int)Math.Max(0, next - first) : 0, default, default, 2, IsLost: true);
                if (i < _result.Frames.Count)
                {
                    Granules -= _result.Frames[i].Granules;
                    _result.Frames.Set(i, lost);
                    _result.Places.Set(i, place);
                }
                else
                {
                    // Their MP3 frames are still walked, in order, since intensity stereo positions carry over.
                    if (i + 1 < _mp3.Count)
                    {
                        _ = _mp3.TryCompute(i + 1);
                    }

                    _result.Frames.Add(lost);
                    _result.Places.Add(place);
                }

                Granules += 2;
            }

            Lost.Add((from, to));
        }
    }
}
