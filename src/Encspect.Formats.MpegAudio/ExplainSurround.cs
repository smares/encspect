namespace Encspect.Formats.MpegAudio;

// The descriptions of what an MP3 Surround element holds. No specification is public: docs/formats/mpeg-audio.md states the syntax.
internal static class ExplainSurround
{
    public const string Unread = "The data behind the CRC. They are not read, since the CRC does not confirm them.";
    public const string Configuration = "How the rest of the element is laid out: the version, the downmix gain and the layers. An element may repeat the last configuration instead of writing it.";
    public const string IsRepeated = "Whether the element writes no configuration and keeps the last one.";
    public const string IsShortForm = "Whether the version and the bit after it are left out, which means version 1.";
    public const string Version = "The version of the configuration: 1 or 2.";
    public const string IsSupported = "A bit that must be 1; a configuration with 0 is refused.";
    public const string DownmixGain = "The gain at which the encoder mixed the five channels into the stereo downmix. Version 1 writes nothing and has 0.63 (-4.01 dB). Version 2 writes a 7-bit code, where code 8 is 0.63 too, or none, which means code 13 (+1.00 dB).";
    public const string IsDefaultDownmixGain = "Whether no gain code is written, so that the gain is the default.";
    public const string Layers = "The layers that follow the configuration, each with its type and, where it states one, the length of its size field. Type 1 is the parameter block, type 2 the converter's flag, type 3 the coherence.";
    public const string Layer = "One layer of the element.";
    public const string Block = "The parameters of the frame's two sets of 576 samples: which channels are active and, for each channel but front left, its level against front left in 20 bands (the LFE in one).";
    public const string ActiveChannels = "The channels that sound in this set, of front left, front right, front center, LFE and the two back channels (the surround channels). The others are silent.";
    public const string IsIndependent = "Whether the first set's levels are coded without those of the element before.";
    public const string IsBackward = "Whether differences over time run from the second set back to the first.";
    public const string Levels = "The levels of this channel against front left, in steps of 3 dB from -24 to +24 dB. The stream holds them as plain numbers or as differences over frequency or over time; shown are the levels.";
    public const string Level = "The levels of one set in dB, one per band from the lowest.";
    public const string UnknownLevels = "Not known: a parameter of the element is coded as differences over time to an element that is missing or invalid, so the refinement bits of none of its parameters can be read, those coded as plain numbers included.";
    public const string Refinement = "Whether this set's levels carry one more bit each, which halves their step from 6 dB to 3 dB. Without it, only even steps occur.";
    public const string Coherence = "How alike each front and back channel are, one value per band and set from 0 (unrelated) to 1 (alike), in sevenths. No decoder the project could compare uses it, and Encspect shows it and does not apply it.";
    public const string CoherenceValues = "The coherence of one set, one value per band from the lowest.";
    public const string ConverterFlag = "The layer that Fraunhofer's MP3 SX converter writes into files it makes from stereo: 1 in every element of its files. Fraunhofer's decoder does not use it.";
    public const string Skipped = "A layer that is skipped: its type is not known, or it is a second parameter block.";
    public const string Padding = "The bits up to the next byte boundary, which are 0.";

    public const string StatDecisions = "What becomes of each frame: its element reads whole and can be applied, it cannot (the downmix stands), or the frame's ancillary data cannot be located.";
    public const string DecisionDecoded = "The element reads whole, and every level it refers to is known.";
    public const string DecisionOff = "The frame has no element that can be applied, so it stays the stereo downmix.";
    public const string DecisionLost = "The frame's main data are missing, so its ancillary data cannot be located. A cut frame has no decision.";
    public const string StatNoElement = "Frames whose ancillary data hold no element.";
    public const string StatCrcFailed = "Frames whose element's CRC-12 differs from the one computed.";
    public const string StatBadLength = "Frames whose element states a wrong length.";
    public const string StatDataInvalid = "Frames whose element breaks a rule: its data end early, a level is outside its 17 steps, or the filling bits are not 0.";
    public const string StatNoConfiguration = "Frames whose element repeats a configuration when none came before.";
    public const string StatUnsupported = "Frames under a configuration that is not supported.";
    public const string StatWaits = "Frames with differences over time to an element that is missing or invalid, until every level is known again.";
    public const string StatOneChannel = "Mono frames, whose elements are not applied.";
    public const string StatIndependent = "The elements whose first set is coded without the element before.";
    public const string StatDelta = "The share of the level parameters, five channels and two sets per element, that are coded as differences over time.";
    public const string StatRefinement = "The share of sets whose levels carry the extra bit.";
    public const string StatActivity = "For each channel, the share of sets in which it sounds.";
    public const string StatChannel = "The sets in which this channel is active.";
    public const string StatGain = "The downmix gain of the configurations received.";
    public const string StatLayers = "The layers of the configurations received.";
    public const string StatConfigurations = "The number of different configurations received.";

    public const string DecisionsSeries = "What becomes of each frame's MP3 Surround element.";
    public const string IndependentSeries = "Whether each frame's element is coded without the one before.";
    public const string DeltaSeries = "The share of each frame's ten level parameter sets coded as differences over time.";
    public const string RefinementSeries = "Whether the levels of each of the frame's two sets carry the extra bit.";
    public const string ActivitySeries = "Which channels are active in each of the frame's two sets.";
    public const string Refined = "The levels carry one more bit, in steps of 3 dB.";
    public const string NotRefined = "The levels have steps of 6 dB.";
    public const string Active = "The channel sounds.";
    public const string Silent = "The channel is silent.";
    public const string Independent = "Coded without the element before.";
    public const string Dependent = "Coded as it may refer to the element before.";
}
