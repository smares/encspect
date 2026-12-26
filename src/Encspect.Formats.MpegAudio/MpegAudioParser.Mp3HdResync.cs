using Encspect.Core;
using Encspect.Formats.MpegAudio.Mp3Hd;

namespace Encspect.Formats.MpegAudio;

public sealed partial class MpegAudioParser
{
    // The lossless frames as they are read, and where the reading finds its place again (docs/design/mp3hd.md, "Finding the place again"): there is no sync word,
    // so only the frame access table tells where every g-th frame starts.
    private sealed class Mp3HdReading
    {
        // The checks that must have been compared, more than half of them holding, for frames after a failed one to stand where no known place follows.
        private const int MajorityChecks = 8;

        private readonly TagPayload _payload;
        private readonly Mp3HdMp3Frames _mp3;
        private readonly Mp3HdStream _result;
        private readonly long _start;
        private readonly long _end;
        private readonly long _framesPerEntry;
        // No lossless frame is made up past this number, whatever a table says.
        private readonly long _maxFrames;

        private bool _isTrusted = true;
        private int _badFrom = -1;
        private long _comparedAtBad;
        private long _heldAtBad;

        // The first frame since the last known place that agreed whose check says nothing, which a zeroed frame's does.
        private int _uncheckedFrom = -1;
        private long _comparedAtUnchecked;
        private long _heldAtUnchecked;

        // The frame at the last known place that agreed. Where the reading turns out to have lost its place, everything from there on is lost: a frame that
        // shifted the ones after it may have passed its own check by chance.
        private int _placeFrom;
        private long _comparedAtPlace;
        private long _heldAtPlace;

        public long Compared;
        public long Held;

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

            // Entry j is the sum of the sizes of g frames of the list 0, frame 0, frame 1, ..., so the first j entries give where frame gj-1 starts.
            Places = new long[table is null || _framesPerEntry <= 0 ? 0 : table.LosslessEntries.Count];
            long sum = 0;
            for (int i = 0; i < Places.Length; i++)
            {
                sum += table!.LosslessEntries[i];
                Places[i] = sum;
            }
        }

        // Where frame g(j+1)-1 starts, from the first frame, as the table has it.
        public long[] Places { get; }

        public long Granules { get; private set; }

        public List<(int From, int To)> Lost { get; } = [];

        // Before frame index is read at position.
        public void CheckPlace(ref long position, int index)
        {
            if (Places.Length == 0 || (index + 1) % _framesPerEntry != 0 || ((index + 1) / _framesPerEntry) - 1 is var entry && entry >= Places.Length)
            {
                return;
            }

            long expected = _start + Places[((index + 1) / _framesPerEntry) - 1];
            if (position == expected)
            {
                (_badFrom, _uncheckedFrom) = (-1, -1);
                (_placeFrom, _comparedAtPlace, _heldAtPlace) = (index, Compared, Held);
                return;
            }

            // Frames of the wrong lengths with no failed check: where one has no check, it is taken for the damage, else the table is taken to be wrong.
            if (_badFrom < 0 && _uncheckedFrom >= 0)
            {
                (_badFrom, _comparedAtBad, _heldAtBad) = (_uncheckedFrom, _comparedAtUnchecked, _heldAtUnchecked);
            }
            else if (_badFrom >= 0 && _isTrusted && expected < _end && expected > _result.Frames[_badFrom].Position && index <= _maxFrames)
            {
                Lose(index, position, expected);
                position = expected;
            }
            else
            {
                _isTrusted = false;
            }
        }

        public void Add(in Mp3HdFrame frame, long comparedBefore, long heldBefore)
        {
            if (_badFrom < 0 && (frame.First.Check == Mp3HdCheck.Fails || (frame.Granules > 1 && frame.Second.Check == Mp3HdCheck.Fails)))
            {
                (_badFrom, _comparedAtBad, _heldAtBad) = (_result.Frames.Count, comparedBefore, heldBefore);
            }

            if (_uncheckedFrom < 0 && (frame.First.Check == Mp3HdCheck.Unchecked || (frame.Granules > 1 && frame.Second.Check == Mp3HdCheck.Unchecked)))
            {
                (_uncheckedFrom, _comparedAtUnchecked, _heldAtUnchecked) = (_result.Frames.Count, comparedBefore, heldBefore);
            }

            _result.Places.Add(Mp3HdPlace.Of(_payload, frame));
            _result.Frames.Add(frame);
            Granules += frame.Granules;
        }

        // Frame index cannot be read: go on at the next known place. False where there is none.
        public bool TrySkip(ref long position, int index)
        {
            if (_isTrusted && Places.Length > 0)
            {
                // The first entry whose frame lies past this one.
                for (long entry = (index + 1) / _framesPerEntry; entry < Places.Length; entry++)
                {
                    long target = ((entry + 1) * _framesPerEntry) - 1;
                    long expected = _start + Places[entry];
                    if (target > index && expected > position && expected < _end && target <= _maxFrames)
                    {
                        Lose((int)target, position, expected);
                        position = expected;
                        return true;
                    }
                }
            }

            LoseUnlessMostHold(position);
            return false;
        }

        // At the end of the reading: past the last known place the end of the data is the only one left.
        public void Finish(long position)
        {
            if (position == _end)
            {
                return;
            }

            // As at a known place: where no check fails, a frame without one is taken for the damage.
            if (_badFrom < 0 && _uncheckedFrom >= 0)
            {
                (_badFrom, _comparedAtBad, _heldAtBad) = (_uncheckedFrom, _comparedAtUnchecked, _heldAtUnchecked);
            }

            LoseUnlessMostHold(position);
        }

        private void LoseUnlessMostHold(long position)
        {
            if (_badFrom < 0)
            {
                return;
            }

            long compared = Compared - _comparedAtBad;
            if (compared < MajorityChecks || (Held - _heldAtBad) * 2 <= compared)
            {
                Lose(_result.Frames.Count, position, position);
            }
        }

        // The frames from the last known place that agreed to to - 1 are lost; the reading would be at position, and goes on at next.
        private void Lose(int to, long position, long next)
        {
            int from = _placeFrom;
            long first = from < _result.Frames.Count ? _result.Frames[from].Position : position;
            (Compared, Held) = (_comparedAtPlace, _heldAtPlace);

            long last = Math.Min(Math.Max(next, first + 1), _end) - 1;
            long at = _payload.RangesOf(first, 1)[0].Offset;
            long atLast = _payload.RangesOf(Math.Max(first, last), 1)[0].Offset;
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

            if (to > from)
            {
                Lost.Add((from, to));
            }

            (_badFrom, _uncheckedFrom) = (-1, -1);
            (_placeFrom, _comparedAtPlace, _heldAtPlace) = (to, Compared, Held);
        }
    }
}
