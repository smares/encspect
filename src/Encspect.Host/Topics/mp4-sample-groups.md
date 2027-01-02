---
id: mp4-sample-groups
title: MP4 sample groups
related: mp4-sample-tables, edit-lists-and-priming, fragmented-mp4, common-encryption, usac
references: ISO/IEC 14496-12 8.6.2, 8.9.2, 8.9.3, 8.9.4, 8.9.5, 10.1
---

**The problem.** Some properties hold for certain samples of a track and not for others: how many samples a decoder needs before it can play from one, or which key encrypts it. Writing the property beside every sample would repeat it thousands of times.

**How it works.** A sample group description box (`sgpd`) lists the possible descriptions of one grouping type, such as `prol`, audio pre-roll. A sample to group box (`sbgp`) then maps runs of consecutive samples to a description by its number, 0 for none. The compact sample to group box (`csgp`) does the same with patterns: a short list of numbers that repeats over a run, which suits a stream with a sync point at regular intervals.

Samples that no box maps belong to the default group, which a `sgpd` box of version 2 or later can name. A track whose samples are all alike needs no `sbgp` box at all.

**Sync samples** are a separate table, `stss`: the samples a decoder can start at. A track without the box claims that every sample is one. Extended HE-AAC has access units that need the ones before them, marked by usacIndependencyFlag 0, so a writer that leaves the box out claims too much; FAAC 3.2 does in Encspect's test files.

**What you see.** Each box with its descriptions, runs and patterns. For Extended HE-AAC the analyzer compares the sync samples and the pre-roll group with each access unit's own flag and warns where a unit that needs others is marked as one a decoder can start at. It does not check the samples of track fragments against groups.
