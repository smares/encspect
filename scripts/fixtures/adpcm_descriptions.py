"""The manifest descriptions of the ADPCM and GSM 6.10 fixtures (tests/fixtures/wav and aiff), which the generators of those folders add to their manifests: what a file holds
and what it tests (make_fixture_readmes.py prints them in the folders' READMEs)."""

NOISE = "FFmpeg 6.1.1 encodes a deterministic noise signal, which drives the quantizer's step or delta over its whole range where the sine fixtures stay in a few values."

DESCRIPTIONS = {
    "wav/built-ms-adpcm-random-stereo": "Microsoft ADPCM, stereo, four blocks of 512 bytes: seeded random codes behind headers that reach every predictor index, the extreme deltas and the extreme samples. It tests the decoder's saturating arithmetic against adpcm_model.py; no encoder writes such headers.",
    "wav/built-ms-adpcm-random-mono-cut-block": "Microsoft ADPCM, mono, four blocks of 256 bytes of seeded random codes, the data cut 101 bytes short of the last block. It tests that a cut last block decodes as far as it goes (its header and the whole bytes of codes).",
    "wav/built-ms-adpcm-coefficient-sets": "Microsoft ADPCM, stereo, whose format chunk lists nine pairs of coefficients, the last two the extremes of 16 bits (32767, -32768 and -32768, 32767), and two blocks of seeded random codes. It tests that the decoder uses the file's pairs, not the standard seven, and clamps its prediction.",
    "wav/built-ima-adpcm-random-stereo": "IMA ADPCM in WAVE, stereo, four blocks of 512 bytes of seeded random codes behind headers with step indexes of 0, 40 and 88 and predictors of the 16-bit extremes. It tests the step table and the clamps against adpcm_model.py and SoX's decoder.",
    "wav/built-ima-adpcm-random-mono-cut-block": "IMA ADPCM in WAVE, mono, three blocks of 256 bytes of seeded random codes, the data cut 70 bytes short of the last block. It tests that a cut last block decodes its header and its whole groups of codes.",
    "wav/built-ima-adpcm-step-index-past-88": "IMA ADPCM in WAVE, mono, two blocks whose headers state step indexes of 89 to 255, which the format does not allow. It tests that the decoder takes them as 88 (the last entry of the step table), as the model does.",
    "wav/built-ima-adpcm-three-channels": "IMA ADPCM in WAVE with three channels, two blocks of 384 bytes of seeded random codes. It tests the interleaving of the groups of 4 bytes a channel in turn beyond stereo.",
    "wav/built-gsm-610-random": "GSM 6.10 in WAVE, six blocks of 65 bytes (two frames each) of seeded random bits, which reach every lag, gain, grid and maximum the 260 bits can state and the saturations of the filters. It tests the decoder against libgsm 1.0.19 (through FFmpeg's libgsm_ms decoder) and the model.",
    "wav/built-gsm-610-random-cut-block": "GSM 6.10 in WAVE, three blocks of seeded random bits cut 20 bytes short of the last block, which holds one whole frame. It tests that the whole frame of a cut block is decoded (FFmpeg drops the block) and that no sample is written past it.",
    "wav/external-adpcm-ms-noise-mono-11025": "Microsoft ADPCM, mono at 11,025 Hz, written by FFmpeg 6.1.1's adpcm_ms encoder from noise. " + NOISE + " It tests the decoder's samples against FFmpeg's decoder, equal.",
    "wav/external-adpcm-ms-noise-stereo-8000": "Microsoft ADPCM, stereo at 8,000 Hz, written by FFmpeg 6.1.1's adpcm_ms encoder with blocks of 512 bytes from noise. " + NOISE + " It tests the decoder's samples against FFmpeg's decoder, equal.",
    "wav/external-adpcm-ima-noise-mono-22050": "IMA ADPCM in WAVE, mono at 22,050 Hz, written by FFmpeg 6.1.1's adpcm_ima_wav encoder from noise. " + NOISE + " It tests the decoder's samples against SoX's decoder, equal; FFmpeg's own decoder differs by a few least significant bits (it rounds each difference another way).",
    "wav/external-adpcm-ima-noise-stereo-8000": "IMA ADPCM in WAVE, stereo at 8,000 Hz, written by FFmpeg 6.1.1's adpcm_ima_wav encoder with blocks of 512 bytes from noise. " + NOISE + " It tests the decoder's samples against SoX's decoder, equal.",
    "wav/external-gsm-ms-noise-8000": "GSM 6.10 in WAVE (the Microsoft variant), mono at 8,000 Hz, written by FFmpeg 6.1.1's libgsm_ms encoder from noise. " + NOISE + " It tests the decoder's samples against libgsm's, equal; FFmpeg's own decoder of the coding differs from libgsm in 228 of its 2,240 samples, where saturation decides.",
    "aiff/built-aifc-ima4-random-mono": "AIFF-C ima4, mono, three packets of 34 bytes of seeded random codes behind headers of 9-bit predictors and step indexes (some past 88). It tests the decoder's samples against adpcm_model.py.",
    "aiff/built-aifc-ima4-random-stereo": "AIFF-C ima4, stereo at 44,100 Hz, four packets a channel of seeded random codes. It tests the order of the packets of the channels (one after another for each 64 samples).",
    "aiff/built-aifc-ima4-random-three-channels-cut-packet": "AIFF-C ima4 with three channels, two packets a channel, the sound data cut 50 bytes short. It tests that only whole packets are decoded.",
    "aiff/built-aifc-gsm-random-mono": "AIFF-C GSM, mono, six frames of 33 bytes of seeded random bits behind the magic nibble. It tests the decoder against libgsm 1.0.19 (FFmpeg's libgsm decoder on the frames as a raw .gsm file) and the model.",
    "aiff/built-aifc-gsm-bad-magic": "AIFF-C GSM, mono, five frames of which the third lacks the magic nibble 0xD, and 20 bytes of a sixth. It tests that the frame without the magic is lost (libgsm refuses it: a finding, no output, the filters reset) with the two frames after it decoded and withheld, and that the partial frame is not decoded.",
    "aiff/external-ima4-noise-mono-22050": "AIFF-C ima4, mono at 22,050 Hz, written by FFmpeg 6.1.1's adpcm_ima_qt encoder from noise. " + NOISE + " It tests the decoder against the model that starts every packet from its header; FFmpeg's decoder keeps the running predictor between packets and differs by at most 127 least significant bits at each packet's start.",
    "aiff/external-ima4-noise-stereo-8000": "AIFF-C ima4, stereo at 8,000 Hz, written by FFmpeg 6.1.1's adpcm_ima_qt encoder from noise. " + NOISE + " It tests the decoder against the model that starts every packet from its header; FFmpeg's decoder keeps the running predictor between packets and differs by at most 127 least significant bits at each packet's start.",
}


def apply(folder, name, manifest):
    """The manifest with its description first, where the fixture has one."""
    text = DESCRIPTIONS.get(f"{folder}/{name}")
    return {"description": text, **manifest} if text else manifest
