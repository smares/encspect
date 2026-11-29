"""Tests of aac_er_model.py, the writer of the error resilient syntax: the RVLC and escape codes are complete prefix codes, the RVLC codewords are symmetric,
the reordering of spectral codewords places every bit once, and the scalefactor bands of the low delay windows are the tables' (4.142 to 4.147): python3 scripts/ci/test_aac_er_model.py"""
import os
import sys
sys.dont_write_bytecode = True
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "fixtures"))
import aac_er_model as E
import aac_model as M


def kraft(codes):
    return sum(2.0 ** -length for length, _ in codes)


def prefix_free(codes):
    texts = [format(code, f"0{length}b") for length, code in codes]
    return not any(a != b and b.startswith(a) for a in texts for b in texts)


def test_codes():
    assert prefix_free(E.RVLC) and prefix_free(E.ESCAPES)
    assert kraft(E.ESCAPES) == 1.0
    # The 15 codewords and the 8 asymmetric ones of Table 4.167 fill the tree to length 9.
    forbidden = [(6, 50), (7, 96), (9, 256), (8, 194), (7, 98), (6, 52), (9, 426), (8, 212)]
    assert prefix_free(E.RVLC + forbidden) and kraft(E.RVLC + forbidden) == 1.0
    for length, code in E.RVLC:
        text = format(code, f"0{length}b")
        assert text == text[::-1], text


def test_reordering():
    config = E.Config(23, 44100, 1, 512, False, False, True)
    ics = E.ErIcs(M.ONLY_LONG, 0, 12, (1,), [[(11, 3), (5, 3), (1, 3), (9, 3)]], 100)
    offsets = E.long_bands(config.index, 512)
    for g, books in enumerate(ics.codebooks()):
        for sfb, book in enumerate(books):
            count = offsets[sfb + 1] - offsets[sfb]
            ics.values[(g, sfb)] = [((i * 5 + sfb) % 9) - 4 if book in (5, 1) and book != 1 else ((i * 3 + sfb) % 3) - 1 if book == 1 else (i + sfb) % 7 for i in range(count)]
    words = E.hcr_words(ics, offsets)
    bits, longest = E.reorder(words, False)
    assert len(bits) == sum(len(w[0]) for w in words)
    assert longest == max(len(w[0]) for w in words)
    assert sorted(bits) == sorted("".join(w[0] for w in words))


def test_bands():
    assert E.long_bands(3, 512)[-1] == 512 and E.long_bands(3, 480)[-1] == 480
    assert len(E.long_bands(3, 512)) - 1 == 36 and len(E.long_bands(5, 512)) - 1 == 37 and len(E.long_bands(7, 512)) - 1 == 31
    assert len(E.long_bands(3, 480)) - 1 == 35 and len(E.long_bands(5, 480)) - 1 == 37 and len(E.long_bands(7, 480)) - 1 == 30


if __name__ == "__main__":
    test_codes()
    test_reordering()
    test_bands()
    print("ok")
