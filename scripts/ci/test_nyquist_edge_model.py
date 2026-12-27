"""Tests of the second model of the Nyquist edge by hand-worked cases: python3 scripts/ci/test_nyquist_edge_model.py"""
import sys
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "fixtures"))

import nyquist_edge_model as model


def brickwall(edge_row, floor=-1200):
    """Rows of 0 dB below the boundary under edge_row and of floor tenths of a dB from it, and eight frames with that shape."""
    levels = [0] * edge_row + [floor * 100] * (512 - edge_row)
    frame = [1.0 if row < edge_row else 10 ** (floor / 100) for row in range(512)]
    return [frame] * 8, levels


class NyquistEdgeModelTests(unittest.TestCase):
    def test_window_at_48_kHz_has_the_designs_15_boundaries(self):
        rows = model.window_rows(48000, 44100)
        self.assertEqual(15, len(rows))
        self.assertEqual((21422, 22078), tuple(round((k + 1) * 48000 / 1024) for k in (rows[0], rows[-1])))

    def test_window_at_192_kHz_has_4_boundaries_for_22050_Hz(self):
        self.assertEqual(4, len(model.window_rows(192000, 44100)))

    def test_boundary_over_N_is_in_where_N_is_a_boundary(self):
        rows = model.window_rows(22050, 11025)  # 5,512.5 Hz is 256 rows of 22,050 / 1,024 Hz
        self.assertEqual(256, rows[-1])

    def test_candidates(self):
        self.assertEqual([8000, 11025, 12000, 16000, 22050, 24000, 32000], model.candidates(44100))
        self.assertEqual(44100, model.candidates(48000)[-1])
        self.assertEqual([], model.candidates(7999))

    def test_brickwall_is_found(self):
        frames, levels = brickwall(470)  # the boundary at 22,031 Hz of a 48 kHz stream
        found = model.edge(frames, levels, 48000, 44100)
        self.assertEqual((22031, 1200, 8, 8), (found["step_frequency"], found["step_tenths"], found["frames_showing"], found["frames_with_signal"]))
        self.assertEqual(-1200, found["above_tenths"])

    def test_edge_under_the_window_is_not_a_local_maximum_inside_it(self):
        frames, levels = brickwall(450)
        self.assertIsNone(model.edge(frames, levels, 48000, 44100))

    def test_fall_that_goes_on_above_N(self):
        frames, levels = brickwall(470, floor=-600)
        levels[492:] = [-90000] * 20  # 30 dB more in the second band above N, over a quarter of the 60 dB step
        self.assertIsNone(model.edge(frames, levels, 48000, 44100))

    def test_no_next_band_under_row_506(self):
        frames, levels = brickwall(470)  # 11,025 Hz in a 24,000 Hz stream: the next band would start at row 514
        self.assertIsNotNone(model.edge(frames, levels, 24000, 22050))

    def test_half_a_band_above_N_counts_row_506(self):
        self.assertIn(11025, model.candidates(12140))  # W is 84 rows, and 42 are left: 465 to 506
        self.assertNotIn(11025, model.candidates(12130))

    def test_half_of_the_frames_with_signal(self):
        frames, levels = brickwall(470)
        flat = [1.0] * 512
        self.assertIsNotNone(model.edge(frames[:4] + [flat] * 4, levels, 48000, 44100))
        self.assertIsNone(model.edge(frames[:3] + [flat] * 4, levels, 48000, 44100))


if __name__ == "__main__":
    unittest.main()
