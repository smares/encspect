namespace Encspect.Formats.MpegAudio;

// What each mp3PRO node is (docs/design/mp3pro.md). The element's bit layout has no public specification; ISO/IEC 14496-3
// 4.4.2.8 and 4.5.2.8 define the band replication data of the same family, and the descriptions cite them where a field has a counterpart.
internal static class ExplainSbr
{
    public const string Elements = "The band replication elements of the stream, one for each frame that has one. An element ends with its frame's own bytes but starts after the frame's main data, so it lies in the ancillary bytes of earlier frames where the bit reservoir reaches back; the list is here, in the region, because a frame's nodes cover only the frame's own bytes.";

    public const string Element = "The band replication element of a frame: the data an mp3PRO decoder uses to rebuild the frequencies above the core's own, stored in ancillary bytes that end with the frame's own and may start in earlier frames. It starts with a prefix, a length and a 7-bit CRC.";
    public const string HasSbrHeader = "Whether the element starts with a band replication header (the prefix's third bit). A header sets the frequency range and the tables the element and the following ones are read with.";
    public const string IsMonoElement = "Whether the element carries one channel (the prefix's last bit). It has to match the core's channel count.";
    public const string ElementLength = "The size of the element's segment in bytes, which is 2 more than the value of its length field where that is below 255 (an 8-bit field, with 8 more bits where it reads 255).";
    public const string CrcVerified = "The 7-bit CRC the encoder stored, from the CRC-8 with the polynomial x^8 + x^6 + x^2 + 1 over the first 60 to 140 bits after it. The analyzer computed the same value: the covered bits are as stored.";
    public const string CrcFailed = "The 7-bit CRC the encoder stored, from the CRC-8 with the polynomial x^8 + x^6 + x^2 + 1 over the first 60 to 140 bits after it. The value the analyzer computed differs: the covered bits changed after encoding, or the element is not mp3PRO's.";

    public const string Header = "The band replication header: the frequency range, the amplitude resolution and the optional settings of the tables that the elements are read with. Its fields correspond to those of ISO/IEC 14496-3 4.4.2.8 (sbr_header).";
    public const string HeaderField1 = "A 2-bit field in front of the header's others, without a counterpart in ISO/IEC 14496-3. Only the value 0 is accepted; a header with another value is rejected.";
    public const string AmplitudeResolution = "The resolution of the envelope levels: 1.5 dB per step where 0, 3 dB where 1 (bs_amp_res, ISO/IEC 14496-3 4.5.2.8).";
    public const string StartFrequency = "Selects the lowest band that is replicated: the index of the first QMF band of the master table, from a table of offsets (bs_start_freq, ISO/IEC 14496-3 4.6.18.3.2).";
    public const string StopFrequency = "Selects the top of the replicated range (bs_stop_freq, ISO/IEC 14496-3 4.6.18.3.2): values 0 to 13 count up from the lowest allowed stop band, 14 and 15 give two and three times the start band.";
    public const string CrossoverBand = "How many bands of the master table above the start frequency are left out of the high frequency range: the first replicated band is the one at this index (bs_xover_band, ISO/IEC 14496-3 4.6.18.3.2).";
    public const string ReservedBits = "Two bits that ISO/IEC 14496-3's header calls bs_reserved. Encoders write 0.";
    public const string HasPatchField = "Whether each channel's data carries a 3-bit field after its inverse filtering modes. The field has no counterpart in ISO/IEC 14496-3; with the value 1 the lower edge of the patches is the crossover band.";
    public const string HasHeaderExtra1 = "Whether the header carries the frequency scale, alter scale and noise band fields (bs_header_extra_1, ISO/IEC 14496-3 4.5.2.8). Without them the defaults 2, 1 and 2 apply.";
    public const string HasHeaderExtra2 = "Whether the header carries the limiter, interpolation and smoothing fields (bs_header_extra_2, ISO/IEC 14496-3 4.5.2.8). Without them the defaults 2, 2, 1 and 1 apply.";
    public const string PseudoStereoWidth = "The width of the pseudo-stereo that a mono stream's decoder applies, from 0 to 3. The field exists in headers of mono elements only and has no counterpart in ISO/IEC 14496-3.";
    public const string FrequencyScale = "How the bands above the crossover are spaced: 0 gives a linear table, 1 to 3 a logarithmic one with 12, 10 or 8 bands per octave (bs_freq_scale, ISO/IEC 14496-3 4.6.18.3.2).";
    public const string AlterScale = "Whether the logarithmic table is warped so that the upper bands are wider (bs_alter_scale, ISO/IEC 14496-3 4.6.18.3.2).";
    public const string NoiseBands = "How many noise floor bands each octave of the replicated range has, from 0 to 3, with at least one band in all (bs_noise_bands, ISO/IEC 14496-3 4.6.18.3.5).";
    public const string LimiterBands = "How finely the limiter that bounds the gain of each band divides the range: a value from 0 to 3, the larger the more bands per octave (bs_limiter_bands, ISO/IEC 14496-3 4.5.2.8).";
    public const string LimiterGains = "The maximum gain the limiter allows: -3 dB, 0 dB, +3 dB or unlimited (bs_limiter_gains, ISO/IEC 14496-3 4.5.2.8).";
    public const string InterpolationFrequency = "The interpolation of the gains across frequency (bs_interpol_freq, ISO/IEC 14496-3 4.5.2.8).";
    public const string SmoothingMode = "The smoothing of the envelope gains over time (bs_smoothing_mode, ISO/IEC 14496-3 4.5.2.8).";
    public const string HeaderExtraBit = "The bit after the header's second group of optional fields. It has no counterpart in ISO/IEC 14496-3.";

    public const string ReplicatedRange = "The band range of the high frequencies the decoder rebuilds, from the crossover band to the stop band, as QMF bands and as frequencies at the output rate (twice the core's). Derived from the header's fields as ISO/IEC 14496-3 4.6.18.3.2 derives them.";
    public const string RangeStart = "The first replicated QMF band (kx) and its frequency at the output rate.";
    public const string RangeStop = "The band above the last replicated one (k2) and its frequency at the output rate.";

    public const string Data = "The element's channel data: how each channel's time grid, the envelope and noise floor levels and the other tools of the frame are coded. Read with the tables of the header in force (ISO/IEC 14496-3 4.4.2.8 describes the counterpart).";
    public const string ContinuityBit = "A bit at the start of the channel data. The encoders of Encspect's test files write it as 1 in their elements, and 0 in the elements of the last frames, whose data no decoder applies. The decoder compares it with the stored value, and a differing value is reported.";
    public const string IsCoupled = "Whether the two channels share their time grid and code the right channel's levels as the balance between them (bs_coupling, ISO/IEC 14496-3 4.5.2.8).";
    public const string HasPseudoStereo = "Whether a mono stream's decoder widens the sound to two channels, a bit the first frames latch for the whole stream. It has no counterpart in ISO/IEC 14496-3.";
    public const string Grid = "The time grid of the channel: its frame class, the number of envelopes, their borders in QMF time slots and, for the variable classes, the pointer (ISO/IEC 14496-3 4.5.2.8, sbr_grid).";
    public const string DeltaDirections = "One bit per envelope and per noise floor of each channel: 0 codes the levels as differences across frequency, 1 as differences over time (bs_df_env and bs_df_noise, ISO/IEC 14496-3 4.5.2.8).";
    public const string InverseFiltering = "The 2-bit inverse filtering mode of the channel, 0 to 3, which steers how the decoder treats the tonal character of the source band before it rebuilds the high frequencies. mp3PRO codes one mode per channel; ISO/IEC 14496-3 4.5.2.8 codes bs_invf_mode per noise floor band, and the modes are not shown to mean the same.";
    public const string FrameField = "A 2-bit field of each channel after its inverse filtering modes, without a counterpart in ISO/IEC 14496-3. Its value is shown without a meaning.";
    public const string PatchField = "A 3-bit field of each channel that the header's patch field switch adds. With the value 1 the lower edge of the patches is the crossover band; it has no counterpart in ISO/IEC 14496-3.";
    public const string EnvelopeData = "The spectral envelope levels of the channel, as Huffman-coded differences across frequency or over time, after a first value of 6 or 7 bits where a frequency-coded envelope starts (bs_data_env, ISO/IEC 14496-3 4.5.2.8).";
    public const string NoiseFloorData = "The noise floor levels of the channel, coded like the envelope levels but with 5-bit first values (bs_data_noise, ISO/IEC 14496-3 4.5.2.8).";
    public const string SlotCodedBlock = "A block that mp3PRO adds after the noise floor data and that ISO/IEC 14496-3 does not have: one bit that says whether it is there, then up to four components that each name a first band, a band count and a range of 9 or 18 time slots, with a coded value per slot.";
    public const string ExtendedData = "Extra bytes after the channel's data, counted by a 4-bit field that reads 15 for 15 or more, which the decoder skips (the counterpart of bs_extended_data, ISO/IEC 14496-3 4.5.2.8).";
    public const string Padding = "Bits after the last field, up to the element's last byte. The element's length rounds up to whole bytes.";

    public const string DecisionDecoded = "What the decoder does with this frame: the element is read and applied as stored (a failed CRC or continuity bit leaves it decoded as read, which the reason says).";
    public const string DecisionReBordered = "What the decoder does with this frame: the first envelope's leading border differs from where the previous frame ended, so the envelope is stretched to the previous border and its levels raised by the logarithm of the length ratio.";
    public const string DecisionOff = "What the decoder does with this frame: no band replication. The frame comes before the first accepted header or after a header whose CRC failed, follows a header whose tables cannot be built or is one of the flush frames at the end of an encode.";
    public const string DecisionLost = "What the decoder does with this frame: nothing applies. The element is missing, cannot be read or breaks a rule, so the frame is lost and the decoder starts its references again after it.";

    public const string FrameClassFixFix = "Both borders of the grid are fixed: the frame splits into 1, 2 or 4 equal envelopes (FIXFIX, ISO/IEC 14496-3 4.5.2.8).";
    public const string FrameClassFixVar = "The leading border is fixed and the trailing border variable (FIXVAR, ISO/IEC 14496-3 4.5.2.8).";
    public const string FrameClassVarFix = "The leading border is variable and the trailing border fixed (VARFIX, ISO/IEC 14496-3 4.5.2.8).";
    public const string FrameClassVarVar = "Both borders are variable (VARVAR, ISO/IEC 14496-3 4.5.2.8).";

    public const string StatSbr = "The band replication data of the stream's frames: how many carry it, the headers, the checksums and how the data is coded.";
    public const string StatFrames = "The frames of the stream that have an element.";
    public const string StatHeaders = "The elements that carry a band replication header and were accepted.";
    public const string StatUnread = "The elements that could not be read: the frame is lost.";
    public const string StatChecksums = "The elements whose 7-bit CRC matches the covered bits.";
    public const string StatChecksumsFailed = "The elements whose 7-bit CRC differs from the one computed.";
    public const string StatFlush = "The last frames after the last readable element, which carry no element or one with the continuity bit 0 and are not an error: encoders write them to flush the decoder.";
    public const string StatDataRate = "The bit rate of the elements: their bytes over the duration of the frames that carry them, with its share of the stream's bit rate.";
    public const string StatDataSize = "The element sizes in bytes per frame: the smallest, the most common and the largest.";
    public const string StatCoreRate = "The sample rate of the MP3 core. The output of an mp3PRO decoder has twice this rate.";
    public const string StatStart = "The start frequency field of the first header, with the QMF band it selects.";
    public const string StatStop = "The stop frequency field of the first header, with the QMF band it selects.";
    public const string StatCrossover = "The crossover band field of the first header.";
    public const string StatAmplitude = "The amplitude resolution field of the first header.";
    public const string StatPatches = "How the replicated range is filled from the bands below the crossover, as ISO/IEC 14496-3 Figure 4.48 lays out the patches: how many there are and, for each, the QMF band it copies from and how many bands it covers.";
    public const string StatPatch = "One patch of the replicated range: the number of bands it fills, and below it the QMF band it starts copying from.";

    public const string StatPatchSource = "The QMF band at which this patch starts copying (ISO/IEC 14496-3 Figure 4.48).";
    public const string StatRange = "The frequencies of the replicated range of the first header, at the output rate.";
    public const string StatHeaderChanges = "Whether later headers change any field that rebuilds the band tables.";
    public const string StatFrameClasses = "How often each frame class occurs, per channel.";
    public const string StatEnvelopes = "How many envelopes each channel's grid has.";
    public const string StatCoupling = "The share of stereo elements whose channels are coupled.";
    public const string StatDelta = "The share of envelopes coded as differences over time rather than across frequency.";
    public const string StatInverseFiltering = "How often each inverse filtering mode occurs, per channel.";
    public const string StatBlocks = "The share of channels whose data carries a slot-coded block.";
    public const string StatPseudoStereo = "Whether a mono stream's decoder widens the sound, and the widths its headers use.";
    public const string StatDecisions = "What the decoder does with each frame: decoded, re-bordered, off or lost.";
    public const string StatDecision = "The frames with this decision.";
    public const string StatDelay = "The delay of the band replication path against the core's own output, in samples at the output rate: 384 from the slot buffer and 578 from the QMF filter pair.";

    public const string DecisionsSeries = "The decision for each frame: decoded, re-bordered, off or lost. The frames after the last element are not counted.";
    public const string FrameClassesSeries = "The frame class of each SBR channel's time grid.";
    public const string EnvelopesSeries = "The number of envelopes of each SBR channel's time grid.";
    public const string CouplingSeries = "Whether each stereo element codes its channels coupled.";
    public const string InverseFilteringSeries = "The inverse filtering mode of each SBR channel.";
    public const string BlocksSeries = "Whether each SBR channel's data carries a slot-coded block.";
    public const string DataSizeSeries = "The size of each frame's element in bytes.";
    public const string CrossoverSeries = "The lower edge of the replicated range under the header in force, in Hz at the output rate.";
    public const string UpperEdgeSeries = "The upper edge of the replicated range under the header in force, in Hz at the output rate.";
    public const string DeltaSeries = "The share of each frame's envelopes coded as differences over time.";
    public const string PseudoStereoSeries = "The pseudo-stereo width of the header in force, from 0 to 3, for each mono frame.";
}
