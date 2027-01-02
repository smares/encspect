---
id: aac-iif
title: AAC Immersive Interchange Format (IIF)
related: aac-object-types, audio-specific-config, media-authenticity
references: ISO/IEC 14496-3:2019/Amd 1:2026 1.5.1.2.43, 4.6.21, Tables 4.260 to 4.276; Encspect fixtures built by hand to these tables
---

**The problem.** Immersive sound is handed from one device to another over a link where delay matters (one can picture a link to headphones or a speaker, though the standard names no device). The receiver has to know what each transmitted signal is and what to do with it.

**How it works.** AAC IIF, audio object type 47, builds on the Low Delay AAC codec and carries lossy or lossless signals. Its configuration, iif_specific_config, names:

- the frame length and window shape,
- the signals on the audio bus, in block streams that may also carry metadata,
- the presentations: channel layouts with optional subsets and how to mix them, higher order Ambisonics, or audio objects,
- the routing of the remaining signals to target devices,
- updates of that configuration and tags on the block streams, such as a language.

**What you see.** An IIF Specific Config node under the AudioSpecificConfig with these parts and their fields. Encspect reads the configuration only; it does not read the access units (iif_access_unit), so it decodes nothing and shows no audio figures.
