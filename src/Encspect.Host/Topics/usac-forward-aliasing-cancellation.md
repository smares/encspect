---
id: usac-forward-aliasing-cancellation
title: Forward aliasing cancellation
related: usac, usac-lpd-core
references: ISO/IEC 23003-3 7.14 (fac_data); libxaac decoder/ixheaacd_acelp_bitparse.c (ixheaacd_fac_decoding)
---

**The problem.** The two cores of USAC window their frames differently. The transform coder overlaps each frame with its neighbors and relies on the overlapping halves to cancel the aliasing the transform leaves; a speech frame has no overlap. Where the stream switches from one to the other, nothing cancels the aliasing of the transform frame's overlapped half.

**How it works.** The encoder sends the missing information as fac_data: the signal that the decoder needs to cancel the aliasing at the border, coded as a gain and blocks of eight values by the algebraic vector quantizer, the same quantizer that codes the LPC filters. A block is a unary-coded quantizer number, a codebook index of four bits for each step of it and, above the fourth, eight extension values. The data follows a transform frame that borders a speech frame, or opens or closes a frame of the linear prediction domain core, and is as long as the window half it replaces: an eighth of the core frame, or a sixteenth for a short window.

**What you see.** A HasFacData flag in a frequency domain channel stream and FAC Data nodes in the linear prediction domain channel streams where the core changes, with the number of values they code. Streams that never switch cores have none.

**Where it is specified.** ISO/IEC 23003-3 describes the transitions with the windows of both cores.
