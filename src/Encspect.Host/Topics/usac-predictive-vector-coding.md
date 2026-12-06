---
id: usac-predictive-vector-coding
title: Predictive vector coding (PVC, eSBR)
related: sbr, usac, usac-harmonic-transposer
references: ISO/IEC 23003-3:2012/Cor 1:2012, 6.1.1.1, 7.5.1.4 and 7.5.1.5.2 (bs_pvc, bs_pvc_mode); WO 2012/126866 A1, page 25 (syntax of SbrInfo); libxaac decoder/ixheaacd_pred_vec_block.c (ixheaacd_pvc_process), ixheaacd_pvc_rom.c, common/ixheaac_sbr_const.h (PVC_NB_HIGH_MODE1, PVC_NB_HIGH_MODE2, PVC_NB_LOW)
---

**The problem.** SBR sends the spectral envelope of the high band as scale factors for every envelope of every frame. At low bitrates that side information is a large part of the stream, yet the envelope is often predictable from the low band that the decoder already has.

**How it works.** In a PVC frame the encoder sends no envelope. It sends a prediction filter ID for each time slot of the frame instead, 16 slots at the ratio 2:1, with runs of equal IDs coded compactly (as one ID and a length in the division modes 0 to 3, as a flag per fixed group of slots in 4 to 7). The decoder takes the energies of three groups of QMF bands just under the crossover, in decibels, smooths them over several slots, and predicts the energy of the high band's groups from them with the coefficients that the ID selects in a table. As libxaac does, the value 1 of bs_pvc_mode predicts 8 high band groups of 8 divided by the PVC rate QMF bands (4 at the ratio 2:1), and the value 2 predicts 6 groups of 12 divided by the rate (6 at 2:1), both from 3 low band groups of 4 bands; the smoothing window is 16 time slots long for the value 1 and 12 for the value 2, or 4 and 3 where the frame's ns_mode (libxaac's name) is set; the noise floor and the added sinusoids are still coded as in a frame without PVC. The adjuster then shapes the patched high band slot by slot with the predicted energies. The smoothing history is carried from one PVC frame to the next; after a frame without PVC, the first PVC frame starts it over from its own first slot.

**What you see.** The "PVC" statistic and series count the SBR frames that use it, and the configuration's "HasPvc" node says whether PVC is enabled, and each frame's "PVC Mode" node holds bs_pvc_mode. The analyzer decodes PVC at the ratio 2:1 for the values 1 and 2 as libxaac does; the value 3 is not decoded: libxaac reads no table index for it and its PVC process returns an error, because no tables exist for it.

**Where it is specified.** PVC belongs to enhanced SBR (ISO/IEC 23003-3), whose text was not at hand; the analyzer follows libxaac.
