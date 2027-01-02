---
id: mp4-track-labels
title: Telling MP4 tracks apart
related: iso-base-media-format, mp4-sample-tables, channel-layouts, common-encryption
references: ISO/IEC 14496-12 8.3.3, 8.4.6, 8.10.4, 8.10.5, 8.15, 13.5, 13.6
---

**The problem.** A file with several audio tracks, such as languages or a commentary, has to tell a player which is which, which belong together and which it may play at all.

**Names.** The media header box (`mdhd`) holds a three-letter language code. The extended language box (`elng`) holds a BCP 47 tag with region or script, such as `pt-BR`, and counts over the code. In a track's user data, a track kind box (`kind`) gives a role by a scheme's URI and value, and label boxes (`labl`) give text for a menu, one per language.

**References.** The track reference box (`tref`) holds one box per kind of relation, each listing track IDs: `chap` for the text track of chapter names, `cdsc` for a description, `adda` for further audio tracks that one track's dynamic range control covers.

**Groups.** The groups list box (`grpl`) of a metadata box holds entity groups. An `altr` group lists alternatives, of which a player takes the first it can decode. A preselection (`prsl`) is one experience to choose, such as dialog in one language, made of one or more tracks, with its own language, kinds and labels; object-based audio uses them.

**Entries that are not what they were.** A restricted entry (`resa`) hides the coding's name so that only players that know the restriction play the track; an incomplete one (`icpa`) marks a track of which some samples may be missing. Both name the original format, which the analyzer reads.

**What you see.** Each box with its fields. The analyzer shows them and does not choose between tracks: it analyzes every audio track.
