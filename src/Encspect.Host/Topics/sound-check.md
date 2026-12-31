---
id: sound-check
title: Sound Check
related: stated-gain-and-loudness, itunes-metadata, iso-base-media-format, loudness, replaygain
references: ISO/IEC 14496-12:2026 12.2.7; ISO/IEC 23003-4 Tables A.47 to A.53 and I.3; mp4ff v0.47.0 (mp4/lou.go); Apple's afinfo and afconvert (--soundcheck-generate)
---

**The problem.** Apple's players have a Sound Check setting that plays tracks at a similar loudness, and files can carry the figures for it.

**Two places.** iTunes writes a comment named **iTunNORM**: in MP4 a freeform [iTunes item](itunes-metadata), in MP3 an [ID3v2](id3v2) comment frame. It holds ten hexadecimal words. MP4 files from Apple's afconvert with Sound Check also have a **ludt** box in the track's user data, the loudness box of [ISO base media](iso-base-media-format): a tlou box for the track, alou for the album, each with stated loudness and peak levels per downmix and DRC set, coded as [MPEG-D](mpeg-d-drc) codes them.

**What the words are.** Apple publishes no definition of iTunNORM. Apple's afinfo names the ten figures of a test file, as pairs for the two channels: an average and a maximum perceived power coefficient, the time of the maximum, the peak amplitude on a 32768 scale and its time. The analyzer writes those names out, reads the first of each pair as the left channel, and lists the higher peak; it does not turn the coefficients into a gain, because no source says which level they aim at.

**What Encspect's test files show.** The file written by afconvert states -11.00 LUFS program loudness and a -3.97 dBFS sample peak in its ludt box, and the peak words of its iTunNORM give the same peak. The files from iTunes 12.13.12.3 have iTunNORM and no ludt box.

**What you see.** A Loudness box with Track Loudness in MP4, the ten words under the iTunNORM value, and the entries under "Stated". These are claims of the file, not measurements made here.
