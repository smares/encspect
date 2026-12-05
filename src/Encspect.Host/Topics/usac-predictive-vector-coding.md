---
id: usac-predictive-vector-coding
title: Predictive vector coding (PVC, eSBR)
related: sbr, usac, usac-harmonic-transposer
references: ISO/IEC 23003-3 (enhanced SBR); libxaac decoder/ixheaacd_pred_vec_block.c, ixheaacd_pvc_rom.c
---

**The problem.** SBR sends the spectral envelope of the high band as scale factors for every envelope of every frame. At low bitrates that side information is a large part of the stream, yet the high band's envelope is often well predictable from the low band that the decoder already has.

**How it works.** In a PVC frame the encoder sends no envelope. It sends a prediction filter ID for each time slot of the frame instead, 16 slots at the ratio 2:1, and a run of equal IDs is coded as one ID and a length. The decoder takes the energies of three groups of QMF bands just under the crossover, in decibels, smooths them over several slots, and predicts the energy of the high band's groups from them with the coefficients that the ID selects in a table. Two modes exist, bs_pvc_mode 1 with 8 high band groups and 2 with 6; the noise floor and the added sinusoids are still coded as in a frame without PVC. The adjuster then shapes the patched high band slot by slot with the predicted energies, and a frame without PVC keeps the history that the next PVC frame smooths over.

**What you see.** The "PVC" statistic and series count the SBR frames that use it, and the configuration's "PVC Mode" node says whether PVC is enabled. The frames' prediction filter IDs are read but not shown as nodes. The analyzer decodes PVC at the ratio 2:1 in modes 1 and 2 as libxaac does; mode 3 is not decoded, because libxaac does not decode it either.

**Where it is specified.** ISO/IEC 23003-3 describes PVC as part of enhanced SBR. The analyzer's tables are libxaac's, written by a script that checks them.
