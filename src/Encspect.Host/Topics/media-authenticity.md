---
id: media-authenticity
title: Media authenticity data
related: usac, aac-raw-data-blocks, aac-object-types
references: ISO/IEC 23003-3:2020/Amd 2:2026 7.19, Tables 157 to 169; ISO/IEC 14496-3:2019/Amd 1:2026 4.5.2.17, Tables 4.59, 4.165 to 4.175; Encspect fixtures built by hand to these tables
---

**The problem.** Someone who receives audio may want to tell whether it still is what a particular source sent. A file's own checksums find damage, not a change made on purpose, since whoever changes the audio can recompute them.

**How it works.** The stream carries signatures over its access units. A *start* entry names a hash algorithm, a provider and a key; a *signature* entry later signs the units since the start. Sequences may overlap so that one can be joined to the next, and resilience levels let a receiver still check part of the stream after units are lost. Timestamps, a UUID and an access unit counter can travel with it. AAC carries the data in an extension payload of type EXT_AUTH_DATA in a fill element, Extended HE-AAC (USAC) in an extension element of type 15. The media authentication itself is outside the audio decoder's scope.

**What you see.** An Authentication Extension node in the fill element or extension element, with one node per entry and its fields; signatures and UUIDs are shown as hexadecimal. Encspect reads these fields only. It does not build the signed data, check a signature or look up a provider or key, so the report says nothing about whether the audio is authentic.
