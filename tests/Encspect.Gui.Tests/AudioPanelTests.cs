using System.Diagnostics;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Encspect.Core;
using Encspect.Gui.ViewModels;
using Encspect.Gui.Views;
using Encspect.Host;

namespace Encspect.Gui.Tests;

// The Audio panels under the graphs (docs/design/spectral-analysis.md, "GUI"): the captions before decoding, the panels after the Decode
// Audio command, the hover, the click to a frame, the keys, and the automation text.
public class AudioPanelTests
{
    private const string CutoffFile = "lossy-lame-v2.flac";

    internal static DetailWindow Open(string fixture, bool decode = true, double width = 1180, double height = 800)
    {
        var window = new DetailWindow(new DetailViewModel(Analyzer.CreateDefault())) { Width = width, Height = height };
        window.Show();
        Task load = window.Model.LoadAsync(fixture);
        UiPump.Until(() => load.IsCompleted);
        if (decode)
        {
            Task task = window.Model.DecodeAudioAsync();
            UiPump.Until(() => task.IsCompleted);
        }

        window.Model.IsGraphsShown = true;
        Settle();
        return window;
    }

    internal static void Settle()
    {
        UiPump.Until(() => true);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
    }

    internal static void Choose(DetailWindow window, string title, GraphForm? form = null)
    {
        window.Model.Graphs.Selected = window.Model.Graphs.Choices.Single(c => c.Title == title);
        if (form is { } kind)
        {
            window.Model.Graphs.SelectForm(kind);
        }

        Settle();
    }

    private static Point Window(DetailWindow window, Point? inView) => window.Graph.TranslatePoint(inView!.Value, window)!.Value;

    [AvaloniaFact]
    public void Before_decoding_a_stream_with_a_decoder_offers_the_command_under_the_heading_audio()
    {
        DetailWindow window = Open(Fixtures.Flac("external-16-stereo-l5.flac"), decode: false);

        GraphChoiceGroup audio = window.Model.Graphs.ChoiceGroups.Single(g => g.Heading == "Audio");
        Assert.Equal("Decode the audio to see its waveform and spectrogram.", audio.Caption);
        Assert.True(audio.OffersDecode);
        Assert.Empty(audio.Choices);
        Assert.True(window.Model.Graphs.CanDecode);
        Button command = window.GraphChoices.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("decode") && b.IsEffectivelyVisible);
        Assert.Equal("Decode Audio", command.Content);
        Assert.True(command.IsEffectivelyVisible);
        Assert.True(command.IsEnabled);

        // The command in the list runs the same decode as the one in the header.
        command.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.True(window.Model.IsDecoding);
        UiPump.Until(() => !window.Model.IsDecoding);
        Settle();
        Assert.Equal(["Waveform", "Spectrogram", "Spectrum", "Figures"], window.Model.Graphs.Choices.Where(c => c.Heading == "Audio").Select(c => c.Title));
        window.Close();
    }

    [AvaloniaFact]
    public void A_pcm_stream_is_listed_with_the_caption_and_the_command_in_place_of_the_chart()
    {
        DetailWindow window = Open(Fixtures.Wav("external-pcm-s16-stereo-44100.wav"), decode: false);

        Assert.True(window.Model.Graphs.HasGraphs);
        Assert.Null(window.Model.Graphs.Selected);
        Assert.Equal("Decode the audio to see its waveform and spectrogram.", window.Model.Graphs.EmptyNote);
        Assert.Equal(window.Model.Graphs.EmptyNote, window.FindControl<TextBlock>("EmptyNote")!.Text);
        Assert.True(window.FindControl<TextBlock>("EmptyNote")!.IsEffectivelyVisible);
        Assert.False(window.Graph.IsEffectivelyVisible);

        Task decode = window.Model.DecodeAudioAsync();
        UiPump.Until(() => decode.IsCompleted);
        Settle();
        Assert.Equal("Spectrogram", window.Model.Graphs.Selected!.Title);
        Assert.False(window.FindControl<TextBlock>("EmptyNote")!.IsEffectivelyVisible);
        Assert.True(window.Graph.IsEffectivelyVisible);
        window.Close();
    }

    // WavPack's DSD is converted to PCM for the measurements: the panels show its waveform, spectrogram, spectrum and figures like any stream's, with no caption of a failure.
    [AvaloniaFact]
    public void After_decoding_a_dsd_stream_the_audio_panels_show_without_a_caption()
    {
        DetailWindow window = Open(Fixtures.WavPack("external-dsd-64.wv"));

        Assert.Null(window.Model.Graphs.SelectedStream!.Caption);
        Assert.Equal(["Waveform", "Spectrogram", "Spectrum", "Figures"], window.Model.Graphs.Choices.Where(c => c.Heading == "Audio").Select(c => c.Title));
        foreach (string title in new[] { "Waveform", "Spectrogram", "Spectrum", "Figures" })
        {
            Choose(window, title);
            Assert.Equal(title, window.Model.Graphs.Selected!.Title);
            Assert.True(title == "Figures" || window.Graph.IsEffectivelyVisible, title);
        }

        window.Close();
    }

    [AvaloniaFact]
    public void A_stream_the_analysis_does_not_decode_says_so_with_the_codec_and_never_that_no_decoder_exists()
    {
        // OptimFROG has no decoder; WavPack has one, but Matroska does not hand zlib-compressed WavPack frames to its codec parser.
        foreach ((string path, string codec) in new[] { (Fixtures.OptimFrog("external-24-stereo.ofr"), "OptimFROG"), (Fixtures.Matroska("external-mkvmerge-zlib-wavpack.mka"), "WavPack") })
        {
            DetailWindow window = Open(path, decode: false);
            AudioCaption caption = window.Model.Graphs.SelectedStream!.Caption!;
            Assert.Equal($"The audio of this {codec} stream is not decoded here.", caption.Text);
            Assert.False(caption.OffersDecode);
            Assert.DoesNotContain("no decoder", caption.Text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(window.GraphChoices.GetVisualDescendants().OfType<Button>(), b => b.Classes.Contains("decode") && b.IsEffectivelyVisible);
            window.Close();
        }
    }

    [AvaloniaFact]
    public void A_stream_that_matroska_hands_to_a_codec_parser_with_a_decoder_offers_decoding()
    {
        DetailWindow window = Open(Fixtures.Matroska("external-ffmpeg-flac.mka"), decode: false);
        GraphChoiceGroup audio = window.Model.Graphs.ChoiceGroups.Single(g => g.Heading == "Audio");
        Assert.True(audio.OffersDecode);
        Assert.True(window.Model.Graphs.CanDecode);
        window.Close();
    }

    [Fact]
    public void The_captions_of_a_decoded_stream_whose_measurements_are_incomplete_name_the_status()
    {
        StreamInfo Stream(StreamMeasurements? measurements, DecodeStatus? decoding) => new()
        {
            Nodes = [],
            Codec = "FLAC",
            SampleRate = 44100,
            Verification = decoding is { } status ? new StreamVerification { Decoding = status } : null,
            Measurements = measurements,
        };

        string? Caption(StreamInfo stream) => AudioPanels.CaptionFor(stream)?.Text;

        Assert.Equal("The audio cannot be decoded: the DSD rate does not convert to a whole output rate.", Caption(Stream(new StreamMeasurements { Status = MeasurementStatus.NotPossible, Reason = "the DSD rate does not convert to a whole output rate" }, DecodeStatus.Decoded)));
        Assert.Equal("The audio cannot be decoded: no decoder for TTA.", Caption(Stream(new StreamMeasurements { Status = MeasurementStatus.NotPossible, Reason = "no decoder for TTA" }, DecodeStatus.NoDecoder)));
        Assert.Equal("The audio cannot be decoded: the stream cannot be decoded.", Caption(Stream(null, DecodeStatus.NotPossible)));
        Assert.Equal("Decoding stopped after 1.5 s of audio; the figures cover what was measured.", Caption(Stream(new StreamMeasurements { Status = MeasurementStatus.Stopped, Samples = 66150, SampleRate = 44100 }, DecodeStatus.Stopped)));
        Assert.Equal("Decoding stopped before any audio was measured.", Caption(Stream(new StreamMeasurements { Status = MeasurementStatus.Stopped }, DecodeStatus.Stopped)));
        Assert.Equal("Measuring stopped where the format of the decoded blocks changed; the figures cover what came before.", Caption(Stream(new StreamMeasurements { Status = MeasurementStatus.FormatChanged, Samples = 1 }, DecodeStatus.Decoded)));
        Assert.Equal("The measuring failed, so the audio has no measured figures.", Caption(Stream(new StreamMeasurements { Status = MeasurementStatus.Failed }, DecodeStatus.Decoded)));
        Assert.Equal("The audio was decoded, but not measured.", Caption(Stream(null, DecodeStatus.Decoded)));
        Assert.Equal("Decoding failed, so the audio has no measured figures.", Caption(Stream(null, DecodeStatus.Failed)));
        Assert.Equal("Decoding stopped before any audio was measured.", Caption(Stream(null, DecodeStatus.Stopped)));
        Assert.Null(Caption(Stream(new StreamMeasurements { Status = MeasurementStatus.Complete }, DecodeStatus.Decoded)));
        Assert.Equal("The decoder outputs 2 channels of the stream's 6, and only those were measured.", Caption(Stream(new StreamMeasurements { Status = MeasurementStatus.Complete, Reason = "the decoder outputs 2 channels of the stream's 6, and only those were measured" }, DecodeStatus.Decoded)));
        Assert.Equal("No audio was measured: 400 samples (less than 0.1 s, 100.0 %) withheld (checksum failed).", Caption(Stream(new StreamMeasurements { Status = MeasurementStatus.Complete, SampleRate = 44100, WithheldSamples = 400, WithheldByReason = new WithheldCounts(0, 0, 0, 0, 400) }, DecodeStatus.Decoded)));
        Assert.Null(AudioPanels.CaptionFor(Stream(null, null) with { Kind = StreamKind.Video }));
        Assert.Equal("The audio of this stream is not decoded here.", AudioPanels.NotDecodedHere(string.Empty));

        // A caption that comes with panels is listed with them, under the heading.
        var stopped = new StreamMeasurements
        {
            Status = MeasurementStatus.Stopped,
            Samples = 100,
            SampleRate = 8000,
            Waveform = new WaveformGrid { Columns = 1, Channels = 1, Minimum = new short[] { -5 }, Maximum = new short[] { 5 } },
        };
        var graphs = new GraphsViewModel();
        graphs.Load(new Report("test", new Node("Root", 0, 0), [], [Stream(stopped, DecodeStatus.Stopped)]));
        GraphChoiceGroup audio = Assert.Single(graphs.ChoiceGroups);
        Assert.Equal("Audio", audio.Heading);
        Assert.StartsWith("Decoding stopped after 0.0 s", audio.Caption, StringComparison.Ordinal);
        Assert.Equal(["Waveform"], audio.Choices.Select(c => c.Title));
    }

    // The captions of the files the decoding cannot measure: a refused
    // first block says why in the decoder's own words, lowercased after the colon. (A stream without a verification, as MPEG audio's, and one that says
    // NoDecoder are not offered the command, and the caption stays "not decoded here".)
    [AvaloniaTheory]
    [InlineData("built-dsd-invalid.wv", "The audio cannot be decoded: the first block with audio cannot be decoded: the DSD block has the mode 2, which is not 0, 1 or 3.")]
    public void After_decoding_a_stream_that_cannot_be_measured_the_caption_says_why_in_place_of_the_panels(string name, string expected)
    {
        DetailWindow window = Open(Fixtures.WavPack(name));

        Assert.Equal(expected, window.Model.Graphs.SelectedStream!.Caption!.Text);
        Assert.False(window.Model.Graphs.SelectedStream.Caption!.OffersDecode);
        Assert.DoesNotContain(window.Model.Graphs.Choices, c => c.Heading == "Audio");
        Assert.Equal("Bitrate", window.Model.Graphs.Selected!.Title);
        Assert.Contains(window.Model.Graphs.ChoiceGroups, g => g.Heading == "Audio" && g.Caption == expected);
        window.Close();
    }

    // An OptimFROG stream has no verification (its parser starts no session); the NoDecoder caption is covered by the synthetic test above.
    [AvaloniaFact]
    public void A_stream_without_a_decoder_offers_no_command_and_is_not_decoded()
    {
        DetailWindow window = Open(Fixtures.OptimFrog("external-24-stereo.ofr"));
        Assert.False(window.Model.CanDecodeAudio);
        Assert.Equal("The audio of this OptimFROG stream is not decoded here.", window.Model.Graphs.SelectedStream!.Caption!.Text);
        Assert.Null(window.Model.Report!.Streams.Single().Measurements);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("tta", "external-11025-stereo.tta")]
    [InlineData("mpeg", "external-lame-cbr128-joint.mp3")]
    public void A_stream_with_a_decoder_offers_the_command_and_is_not_decoded_until_asked(string folder, string name)
    {
        DetailWindow window = Open(folder == "tta" ? Fixtures.Tta(name) : Fixtures.Mpeg(name), decode: false);
        Assert.True(window.Model.CanDecodeAudio);
        Assert.True(window.Model.Graphs.SelectedStream!.Caption!.OffersDecode);
        Assert.Null(window.Model.Report!.Streams.Single().Measurements);
        window.Close();
    }

    [AvaloniaFact]
    public void After_decoding_the_panels_are_listed_and_the_spectrogram_is_chosen()
    {
        DetailWindow window = Open(Fixtures.Measurement(CutoffFile));

        GraphChoiceGroup audio = window.Model.Graphs.ChoiceGroups.Single(g => g.Heading == "Audio");
        Assert.Equal(["Waveform", "Spectrogram", "Spectrum", "Figures"], audio.Choices.Select(c => c.Title));
        Assert.Null(audio.Caption);
        Assert.Equal("Spectrogram", window.Model.Graphs.Selected!.Title);
        Assert.IsType<SpectrogramGraph>(window.Graph.Graph);
        Assert.Equal("Audio", window.Model.Graphs.Graph!.Heading);
        Assert.All(audio.Choices, c => Assert.False(string.IsNullOrEmpty(c.Description)));
        Assert.Equal(["Summary", "Bit Distribution", "Prediction", "Other", "Audio"], window.Model.Graphs.ChoiceGroups.Select(g => g.Heading));

        // The Spectrum of one channel has one line; the figures are text, not a chart.
        Choose(window, "Spectrum");
        Assert.True(window.Model.Graphs.HasForms);
        Assert.Equal(["Combined", "Replicated Bands"], window.Model.Graphs.Forms.Select(f => f.Title));
        Choose(window, "Figures");
        Assert.True(window.FindControl<ScrollViewer>("FiguresScroll")!.IsEffectivelyVisible);
        Assert.False(window.Graph.IsEffectivelyVisible);
        string[] names = [.. window.Model.Graphs.Figures!.Select(l => l.Name)];
        Assert.Contains("Spectral Cutoff", names);
        Assert.Contains("Spectral Bandwidth", names);
        Assert.Contains("Sample Peak", names);
        Assert.All(window.Model.Graphs.Figures!, l => Assert.False(string.IsNullOrEmpty(l.Description)));
        window.Close();
    }

    [AvaloniaFact]
    public void Hovering_the_spectrogram_shows_time_frequency_and_level_and_the_cutoff_on_its_line()
    {
        DetailWindow window = Open(Fixtures.Measurement(CutoffFile));
        var graph = (SpectrogramGraph)window.Graph.Graph!;
        Assert.Equal(512, graph.Rows);

        int column = graph.Columns / 2;
        int row = 100;
        window.MouseMove(Window(window, window.Graph.PointOfCell(column, row)));
        Assert.Equal(column, window.Graph.HoverIndex);
        Assert.Equal(row, window.Graph.HoverRow);
        string text = window.Graph.HoverText!;
        Assert.Equal(graph.DescribeCell(column, row), text);
        Assert.Matches(new Regex(@"^\d:\d\d\.\d · [\d,]+ Hz · -?\d+ dB$"), text);
        Assert.DoesNotContain("Spectral cutoff", text, StringComparison.Ordinal);

        // The row of a frequency is 43 Hz wide at 44.1 kHz: the text names the middle of it.
        Assert.Contains($" · {AudioGraph.Hertz(graph.RowCenterHertz(row))} · ", text, StringComparison.Ordinal);

        // On the cutoff's line the text carries its figures, as the CLI words them.
        int cutoffRow = graph.RowOfHertz(graph.Cutoff!.Frequency - 1);
        window.MouseMove(Window(window, window.Graph.PointOfCell(column, cutoffRow)));
        Assert.EndsWith(" · Spectral cutoff: 18,906 Hz (a step of 61.6 dB, transition from 18,648 Hz, in 20 of 20 frames with signal)", window.Graph.HoverText, StringComparison.Ordinal);

        window.MouseMove(new Point(2, 2));
        Assert.Null(window.Graph.HoverText);
        window.Close();
    }

    [AvaloniaFact]
    public void Hovering_the_spectrum_and_the_waveform_name_their_point()
    {
        DetailWindow window = Open(Fixtures.Measurement(CutoffFile));
        Choose(window, "Spectrum");
        var spectrum = (SpectrumGraph)window.Graph.Graph!;
        window.MouseMove(Window(window, window.Graph.PointOfCell(200)));
        Assert.Equal(200, window.Graph.HoverIndex);
        Assert.Matches(new Regex(@"^[\d,]+ Hz · -?\d+\.\d dB$"), window.Graph.HoverText!);
        Assert.Equal(spectrum.Describe(200), window.Graph.HoverText);

        int cutoffRow = spectrum.RowOfHertz(spectrum.Cutoff!.Frequency - 1);
        window.MouseMove(Window(window, window.Graph.PointOfCell(cutoffRow)));
        Assert.Contains("Spectral cutoff: 18,906 Hz", window.Graph.HoverText, StringComparison.Ordinal);

        Choose(window, "Waveform");
        var waveform = (WaveformGraph)window.Graph.Graph!;
        window.MouseMove(Window(window, window.Graph.PointOfCell(waveform.Columns / 2)));
        Assert.Matches(new Regex(@"^\d:\d\d\.\d · front center -?[\d,]+ to -?[\d,]+ \(16-bit sample codes\)$"), window.Graph.HoverText!);
        window.Close();
    }

    // A Nyquist edge is a dashed line at its rate's Nyquist frequency, and the hover near it says the step.
    [AvaloniaFact]
    public void The_spectrum_draws_and_names_a_Nyquist_edge()
    {
        DetailWindow window = Open(Fixtures.Measurement("synthetic-nyquist-lines-22050-48000.flac"));
        Choose(window, "Spectrum");
        var spectrum = (SpectrumGraph)window.Graph.Graph!;
        NyquistEdge edge = Assert.Single(spectrum.NyquistEdges);
        Assert.Equal(44100, edge.LowerRate);
        Assert.Equal("Nyquist of 44,100 Hz", SpectrumGraph.NyquistEdgeLabel(edge));

        int row = spectrum.RowOfHertz(22050);
        Assert.True(spectrum.IsOnNyquistEdge(edge, row));
        window.MouseMove(Window(window, window.Graph.PointOfCell(row)));
        Assert.Contains("Nyquist edge: a step of ", window.Graph.HoverText, StringComparison.Ordinal);
        Assert.Contains("(the Nyquist frequency of 44,100 Hz)", window.Graph.HoverText, StringComparison.Ordinal);
        window.Close();
    }

    // The Nyquist edges are drawn in the views that draw the cutoff, and in no other.
    [AvaloniaFact]
    public void Only_the_combined_and_per_channel_views_draw_the_Nyquist_edges()
    {
        DetailWindow window = Open(Fixtures.Measurement("lossy-stereo-lame-j-b64.flac"));
        Choose(window, "Spectrum");
        Assert.Equal(["Combined", "Per Channel", "Mid/Side", "Coherence", "Replicated Bands"], window.Model.Graphs.Forms.Select(f => f.Title));
        foreach (GraphForm form in new[] { GraphForm.Combined, GraphForm.PerChannel, GraphForm.MidSide, GraphForm.Coherence, GraphForm.ReplicatedBands })
        {
            Choose(window, "Spectrum", form);
            var spectrum = (SpectrumGraph)window.Graph.Graph!;
            Assert.Equal(form, spectrum.View);
            Assert.Equal(form is GraphForm.Combined or GraphForm.PerChannel ? 1 : 0, spectrum.NyquistEdges.Count);
        }

        window.Close();
    }

    [AvaloniaFact]
    public void Clicking_the_spectrogram_selects_the_frame_near_that_time()
    {
        DetailWindow window = Open(Fixtures.Measurement(CutoffFile));
        var graph = (SpectrogramGraph)window.Graph.Graph!;
        SampleLocator locator = graph.Locator!;
        Assert.Equal(44100, locator.Total);

        long previous = -1;
        foreach (int column in new[] { 1, graph.Columns / 3, graph.Columns - 2 })
        {
            Point point = Window(window, window.Graph.PointOfCell(column, 200));
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Assert.Equal(NodeKind.Frame, window.Model.SelectedNode!.Kind);
            long offset = window.Model.SelectedNode.Node.Offset;
            Assert.Equal(locator.FrameOffsetAt(graph.PositionOfColumn(column)), offset);
            Assert.True(offset > previous);
            previous = offset;

            // The mark is the column that was clicked, not the column an estimate of the frame's first sample falls in.
            Assert.Equal(column, window.Graph.MarkedIndex);
        }

        // Selecting a frame in the tree marks the column of its estimated first sample, and no longer the clicked one.
        long second = (long)window.Model.Report!.Streams[0].Series[0].X.Span[2];
        window.Model.SelectFrameAt(second);
        Assert.Equal(graph.IndexOfFrame(second), window.Graph.MarkedIndex);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("flac", "built-first-frame-removed-md5-zero.flac", 4096)]
    [InlineData("monkeys-audio", "built-seek-first-entry-off.ape", 0)]
    public void A_stream_whose_frames_start_late_or_lose_the_first_is_located_from_where_its_frames_start(string folder, string name, long origin)
    {
        DetailWindow window = Open(Path.Combine(Fixtures.Directory, folder, name));
        var graph = (SpectrogramGraph)window.Graph.Graph!;
        SampleLocator locator = graph.Locator!;
        Assert.Equal(origin, locator.Base);
        Assert.Equal(locator.Base, graph.Measurements.FirstPosition + graph.Measurements.Samples + graph.Measurements.LostSamples - graph.Measurements.LeadingLostSamples - locator.Total);

        // The first column leads to the first frame and the last to the last.
        long firstFrame = (long)graph.Stream.Series.First(s => s.Axis == SeriesAxis.FrameOffset).X.Span[0];
        Assert.Equal(origin > 0 ? firstFrame : graph.Locator!.FrameOffsetAt(graph.PositionOfColumn(0)), graph.FrameAt(0, null));
        Assert.True(origin == 0 || graph.FrameAt(0, null) == firstFrame);
        Assert.Equal(locator.Count - 1, locator.FrameIndexAt(locator.Base + locator.Total - 1));
        Assert.Equal(0, locator.FrameIndexAt(locator.Base + 1));
        window.Close();
    }

    [AvaloniaFact]
    public void A_stream_whose_last_frame_is_cut_is_located_over_all_its_frames()
    {
        // The last of 20,000 samples' frames is cut by the end of the file: the decoder delivers 18,432, the stream's samples count the cut
        // frame, and the measured positions end where the units do (the trailing lost samples), so the located span is the stream's.
        DetailWindow window = Open(Path.Combine(Fixtures.Directory, "monkeys-audio", "built-old-3860-last-frame-cut.ape"));
        Choose(window, "Waveform");
        var graph = (WaveformGraph)window.Graph.Graph!;
        StreamMeasurements measured = graph.Measurements;
        Assert.Equal((0L, 18432L, 1568L), (measured.FirstPosition, measured.Samples, measured.TrailingLostSamples));
        Assert.Equal(measured.LostSamples, measured.TrailingLostSamples);
        SampleLocator locator = graph.Locator!;
        Assert.Equal((0L, graph.Stream.Samples), (locator.Base, locator.Total));
        Assert.Equal(locator.Count - 1, locator.FrameIndexAt(locator.Base + locator.Total - 1));
        Assert.Equal(locator.Count - 1, locator.FrameIndexAt(measured.FirstPosition + measured.Samples + 1));
        window.Close();
    }

    [Fact]
    public void A_grid_without_columns_has_no_panel()
    {
        var measurements = new StreamMeasurements
        {
            Status = MeasurementStatus.Complete,
            SampleRate = 44100,
            Channels = 1,
            ChannelsMeasured = 1,
            Spectrogram = new SpectrogramGrid { Columns = 0, HopsPerColumn = 1, HopSamples = 2048, Power = Array.Empty<byte>() },
            Waveform = new WaveformGrid { Columns = 0, Channels = 1, Minimum = Array.Empty<short>(), Maximum = Array.Empty<short>() },
        };
        var stream = new StreamInfo { Nodes = [], Codec = "FLAC", SampleRate = 44100, Measurements = measurements };
        Assert.Empty(AudioPanels.EntriesFor(stream));
    }

    [AvaloniaFact]
    public void Clicking_the_waveform_selects_a_frame_and_the_spectrum_selects_none()
    {
        DetailWindow window = Open(Fixtures.Measurement(CutoffFile));
        Choose(window, "Waveform");
        var waveform = (WaveformGraph)window.Graph.Graph!;
        Point point = Window(window, window.Graph.PointOfCell(waveform.Columns - 2));
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Assert.Equal(NodeKind.Frame, window.Model.SelectedNode!.Kind);
        TreeRow selected = window.Model.SelectedNode;

        Choose(window, "Spectrum");
        point = Window(window, window.Graph.PointOfCell(10));
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Assert.Same(selected, window.Model.SelectedNode);
        Assert.Null(window.Graph.MarkedIndex);
        window.Close();
    }

    [AvaloniaFact]
    public void A_pcm_file_has_panels_and_a_click_selects_nothing()
    {
        DetailWindow window = Open(Fixtures.Wav("external-pcm-s16-stereo-44100.wav"));
        var graph = (SpectrogramGraph)window.Graph.Graph!;
        Assert.Null(graph.Locator);
        TreeRow? before = window.Model.SelectedNode;
        Point point = Window(window, window.Graph.PointOfCell(graph.Columns / 2, 100));
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Assert.Same(before, window.Model.SelectedNode);
        Assert.Matches(new Regex(@"^\d:\d\d\.\d · [\d,]+ Hz · "), window.Graph.HoverText!);
        window.Close();
    }

    [AvaloniaFact]
    public void The_keys_move_the_cursor_over_the_spectrogram_and_enter_selects_the_frame()
    {
        DetailWindow window = Open(Fixtures.Measurement(CutoffFile));
        var graph = (SpectrogramGraph)window.Graph.Graph!;
        window.Graph.Focus();

        window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
        Assert.Equal(0, window.Graph.HoverIndex);
        int row = window.Graph.HoverRow;
        Assert.Equal(graph.RowOfHertz(graph.Cutoff!.Frequency - 1), row);
        for (int i = 0; i < 4; i++)
        {
            window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
        }

        Assert.Equal(4, window.Graph.HoverIndex);
        window.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, null);
        Assert.Equal(3, window.Graph.HoverIndex);
        window.KeyPress(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, null);
        Assert.Equal(row + 1, window.Graph.HoverRow);
        window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        Assert.Equal(row - 1, window.Graph.HoverRow);
        Assert.Equal(graph.DescribeCell(3, row - 1), window.Graph.HoverText);

        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Assert.Equal(graph.Locator!.FrameOffsetAt(graph.PositionOfColumn(3)), window.Model.SelectedNode!.Node.Offset);
        window.KeyPress(Key.End, RawInputModifiers.None, PhysicalKey.End, null);
        Assert.Equal(graph.Columns - 1, window.Graph.HoverIndex);
        window.KeyPress(Key.Home, RawInputModifiers.None, PhysicalKey.Home, null);
        Assert.Equal(0, window.Graph.HoverIndex);
        window.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, null);
        Assert.Equal(0, window.Graph.HoverIndex);

        // The spectrum and the waveform answer Left and Right, Home and End as the lines do.
        Choose(window, "Spectrum");
        window.Graph.Focus();
        window.KeyPress(Key.Home, RawInputModifiers.None, PhysicalKey.Home, null);
        Assert.Equal(0, window.Graph.HoverIndex);
        window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
        Assert.Equal(1, window.Graph.HoverIndex);
        window.KeyPress(Key.End, RawInputModifiers.None, PhysicalKey.End, null);
        Assert.Equal(511, window.Graph.HoverIndex);
        window.Close();
    }

    [AvaloniaFact]
    public void The_graphs_name_and_help_text_say_what_the_picture_shows()
    {
        DetailWindow window = Open(Fixtures.Measurement(CutoffFile));
        Assert.Equal("Spectrogram", AutomationProperties.GetName(window.Graph));
        string help = AutomationProperties.GetHelpText(window.Graph)!;
        Assert.Contains("frequency from 0 Hz to 22,050 Hz", help, StringComparison.Ordinal);
        Assert.Contains("level from -160 to 0 dB", help, StringComparison.Ordinal);
        Assert.Contains("Spectral cutoff: 18,906 Hz", help, StringComparison.Ordinal);

        window.MouseMove(Window(window, window.Graph.PointOfCell(5, 50)));
        Assert.EndsWith(window.Graph.HoverText!, AutomationProperties.GetHelpText(window.Graph), StringComparison.Ordinal);

        Choose(window, "Waveform");
        Assert.Equal("Waveform", AutomationProperties.GetName(window.Graph));
        Assert.Contains("1 channel over 0:01.0, in 16-bit sample codes", AutomationProperties.GetHelpText(window.Graph), StringComparison.Ordinal);
        Choose(window, "Spectrum");
        Assert.Equal("Spectrum", AutomationProperties.GetName(window.Graph));
        Assert.Contains("Level in dB from 0 Hz to 22,050 Hz", AutomationProperties.GetHelpText(window.Graph), StringComparison.Ordinal);

        // The entries and the command have names.
        Assert.Contains(window.GraphChoices.GetVisualDescendants().OfType<Button>(), b => AutomationProperties.GetName(b) == "Spectrogram");
        window.Close();
    }

    [AvaloniaFact]
    public void A_stream_of_several_channels_has_a_lane_for_each_and_a_spectrum_for_each()
    {
        DetailWindow window = Open(Fixtures.Flac("external-16-6ch.flac"));
        Choose(window, "Waveform");
        var waveform = (WaveformGraph)window.Graph.Graph!;
        Assert.Equal(6, waveform.Channels);
        IReadOnlyList<Rect> lanes = window.Graph.WaveformLanes()!;
        Assert.Equal(6, lanes.Count);
        Assert.All(lanes.Zip(lanes.Skip(1)), p => Assert.True(p.First.Bottom < p.Second.Top));

        window.MouseMove(Window(window, new Point(window.Graph.AudioPlotArea()!.Value.Center.X, lanes[2].Center.Y)));
        Assert.Contains("front left", window.Graph.HoverText, StringComparison.Ordinal);
        Assert.Contains("LFE", window.Graph.HoverText, StringComparison.Ordinal);

        Choose(window, "Spectrum");
        Assert.True(window.Model.Graphs.HasForms);
        Assert.Equal(["Combined", "Per Channel", "Mid/Side", "Coherence", "Replicated Bands"], window.Model.Graphs.Forms.Select(f => f.Title));
        Choose(window, "Spectrum", GraphForm.PerChannel);
        var spectrum = (SpectrumGraph)window.Graph.Graph!;
        Assert.Equal(6, spectrum.Lines);
        window.MouseMove(Window(window, window.Graph.PointOfCell(40)));
        Assert.Contains("front left", window.Graph.HoverText, StringComparison.Ordinal);
        Assert.Contains("front right", window.Graph.HoverText, StringComparison.Ordinal);

        // The text names every line, so every line has its dot, each at its own level.
        Rect plot = window.Graph.AudioPlotArea()!.Value;
        IReadOnlyList<Point> dots = window.Graph.SpectrumDotsOf(40)!;
        Assert.Equal(6, dots.Count);
        for (int line = 0; line < dots.Count; line++)
        {
            double level = spectrum.ValueAt(line, 40);
            double expected = plot.Bottom - ((level - spectrum.AxisBottom) / (spectrum.AxisTop - spectrum.AxisBottom) * plot.Height);
            Assert.Equal(expected, dots[line].Y, 6);
        }

        Assert.True(dots.Select(d => d.Y).Distinct().Count() > 1);
        Assert.Contains("Legend: front left, front right", AutomationProperties.GetHelpText(window.Graph), StringComparison.Ordinal);

        window.Close();
    }

    // The pair of channels the layout names front left and front right has a mid and a side line, each with a legend entry, a dot and, where one is found, a cutoff.
    [AvaloniaFact]
    public void A_stream_with_a_pair_of_channels_has_a_mid_and_a_side_line()
    {
        DetailWindow window = Open(Fixtures.Flac("external-16-stereo-l5.flac"));
        Choose(window, "Spectrum");
        Assert.Equal(["Combined", "Per Channel", "Mid/Side", "Coherence", "Replicated Bands"], window.Model.Graphs.Forms.Select(f => f.Title));
        Choose(window, "Spectrum", GraphForm.MidSide);
        var spectrum = (SpectrumGraph)window.Graph.Graph!;

        Assert.Equal(2, spectrum.Lines);
        Assert.Equal(["mid", "side"], Enumerable.Range(0, 2).Select(spectrum.LineName));
        Assert.True(spectrum.Line(0).Span.SequenceEqual(spectrum.Spectrum.MidSide!.Mid.Span));
        Assert.True(spectrum.Line(1).Span.SequenceEqual(spectrum.Spectrum.MidSide!.Side.Span));
        window.MouseMove(Window(window, window.Graph.PointOfCell(40)));
        Assert.Contains("mid ", window.Graph.HoverText, StringComparison.Ordinal);
        Assert.Contains("side ", window.Graph.HoverText, StringComparison.Ordinal);
        Assert.Equal(2, window.Graph.SpectrumDotsOf(40)!.Count);
        Assert.Contains("Legend: mid, side", AutomationProperties.GetHelpText(window.Graph), StringComparison.Ordinal);
        window.Close();
    }

    // Step 8: the Coherence form draws the coherence of each row and the share of frames as two lines from 0 to 100 %, with the start and the stated bound as lines.
    [AvaloniaFact]
    public void The_coherence_form_has_the_rows_and_the_shares_of_the_pair_as_percent()
    {
        DetailWindow window = Open(Fixtures.Flac("external-16-stereo-l5.flac"));
        Choose(window, "Spectrum");
        Choose(window, "Spectrum", GraphForm.Coherence);
        var spectrum = (SpectrumGraph)window.Graph.Graph!;

        Assert.Equal(2, spectrum.Lines);
        Assert.Equal("%", spectrum.Unit);
        Assert.Equal((0, 100), (spectrum.AxisBottom, spectrum.AxisTop));
        Assert.Equal(["inter-channel coherence", "share of frames"], Enumerable.Range(0, 2).Select(spectrum.LineName));
        Assert.True(spectrum.Line(0).Span.SequenceEqual(spectrum.Spectrum.Coherence!.Rows.Span));
        Assert.True(spectrum.Line(1).Span.SequenceEqual(spectrum.Spectrum.Coherence!.Shares.Span));
        Assert.Contains("Inter-channel coherence: ", spectrum.CoherenceText, StringComparison.Ordinal);
        window.MouseMove(Window(window, window.Graph.PointOfCell(40)));
        Assert.Contains("inter-channel coherence ", window.Graph.HoverText, StringComparison.Ordinal);
        Assert.Contains(" %", window.Graph.HoverText, StringComparison.Ordinal);
        Assert.Contains("Legend: inter-channel coherence, share of frames", AutomationProperties.GetHelpText(window.Graph), StringComparison.Ordinal);
        window.Close();
    }

    // Step 9: the Replicated Bands form draws the share of frames in which each band matches the band an offset lower, in percent, with the offset in the hover text and the figure's text.
    [AvaloniaFact]
    public void The_replicated_bands_form_has_the_shares_of_the_bands_as_percent_and_names_the_offset()
    {
        DetailWindow window = Open(Fixtures.Measurement("synthetic-replicated-copy-5000.flac"));
        Choose(window, "Spectrum");
        Choose(window, "Spectrum", GraphForm.ReplicatedBands);
        var spectrum = (SpectrumGraph)window.Graph.Graph!;

        Assert.Equal(1, spectrum.Lines);
        Assert.Equal("%", spectrum.Unit);
        Assert.Equal((0, 100), (spectrum.AxisBottom, spectrum.AxisTop));
        Assert.StartsWith("Replicated bands: from ", spectrum.ReplicatedText, StringComparison.Ordinal);
        Assert.InRange(spectrum.ReplicatedStart!.Value, 7000, 8500);
        window.MouseMove(Window(window, window.Graph.PointOfCell(250)));
        Assert.Contains(" lower", window.Graph.HoverText, StringComparison.Ordinal);
        Assert.Contains(" %", window.Graph.HoverText, StringComparison.Ordinal);
        Assert.False(string.IsNullOrEmpty(spectrum.Description));
        window.Close();
    }

    [AvaloniaFact]
    public void The_figures_name_the_mid_and_side_cutoffs_and_the_holes()
    {
        DetailWindow window = Open(Fixtures.Flac("external-16-stereo-l5.flac"));
        Choose(window, "Figures");
        string[] names = [.. window.Model.Graphs.Figures!.Select(l => l.Name)];

        Assert.Contains("Mid/Side", names);
        Assert.Contains("Inter-Channel Coherence", names);
        Assert.Contains("Spectral Holes", names);
        window.Close();
    }

    [Fact]
    public void The_ramp_is_the_magma_table_through_a_fixed_range()
    {
        Assert.Equal(256, MagmaRamp.Entries);
        Assert.Equal(256 * 3, MagmaRamp.Rgb.Length);

        // The first and last entries of matplotlib's _magma_data, [0.001462, 0.000466, 0.013866] and [0.987053, 0.991438, 0.749504], times 255.
        Assert.Equal([0, 0, 4], MagmaRamp.Rgb[..3].ToArray());
        Assert.Equal([252, 253, 191], MagmaRamp.Rgb[^3..].ToArray());

        // Brightness rises through the table, so a louder cell is a lighter one: by steps of sixteen entries it never falls.
        for (int i = 16; i < MagmaRamp.Entries; i++)
        {
            Assert.True(Luminance(i) > Luminance(i - 16), $"entry {i}");
        }

        // The grid's byte is the level plus 200: 0 is no data, -160 dB and below the first entry, 0 dB and above the last.
        Assert.Equal(0, GraphView.RampColor(0).A);
        Assert.Equal(0, GraphView.RampIndex(-199));
        Assert.Equal(0, GraphView.RampIndex(-160));
        Assert.Equal(255, GraphView.RampIndex(0));
        Assert.Equal(255, GraphView.RampIndex(20));
        Assert.Equal(128, GraphView.RampIndex(-80));
        Assert.Equal(Color.FromRgb(0, 0, 4), GraphView.RampColor(1));
        Assert.Equal(Color.FromRgb(252, 253, 191), GraphView.RampColor(220));
        Assert.Equal(Color.FromRgb(MagmaRamp.Rgb[128 * 3], MagmaRamp.Rgb[(128 * 3) + 1], MagmaRamp.Rgb[(128 * 3) + 2]), GraphView.RampColor(120));

        static double Luminance(int i) => (0.2126 * MagmaRamp.Rgb[i * 3]) + (0.7152 * MagmaRamp.Rgb[(i * 3) + 1]) + (0.0722 * MagmaRamp.Rgb[(i * 3) + 2]);
    }

    [AvaloniaFact]
    public void The_spectrogram_draws_the_grid_through_the_ramp_in_light_and_dark_mode()
    {
        foreach (Avalonia.Styling.ThemeVariant variant in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
        {
            Application.Current!.RequestedThemeVariant = variant;
            DetailWindow window = Open(Fixtures.Measurement("synthetic-sweep.flac"));
            Rect plot = window.Graph.AudioPlotArea()!.Value;
            var graph = (SpectrogramGraph)window.Graph.Graph!;
            Avalonia.Media.Imaging.WriteableBitmap frame = window.CaptureRenderedFrame()!;

            // The picture holds the ramp's colors: a pixel inside the plot is one of its entries (scaled cells may blend two neighbors).
            Point inView = window.Graph.TranslatePoint(new Point(plot.Left + (plot.Width / 2), plot.Bottom - 2), window)!.Value;
            Assert.NotEqual(0, frame.PixelSize.Width);
            Assert.True(PixelAt(frame, inView, window) is { A: 255 });

            // The sweep rises from low to high frequencies: the loudest row of the first columns is below that of the last.
            int Loudest(int column) => Enumerable.Range(0, graph.Rows).MaxBy(r => graph.Cell(column, r));
            Assert.True(Loudest(1) < Loudest(graph.Columns - 6), $"{Loudest(1)} against {Loudest(graph.Columns - 6)}");
            window.Close();
        }

        Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Default;
    }

    private static Color PixelAt(Avalonia.Media.Imaging.WriteableBitmap frame, Point point, TopLevel window)
    {
        double scale = window.RenderScaling;
        using Avalonia.Platform.ILockedFramebuffer buffer = frame.Lock();
        int x = (int)(point.X * scale);
        int y = (int)(point.Y * scale);
        byte[] pixel = new byte[4];
        System.Runtime.InteropServices.Marshal.Copy(buffer.Address + (y * buffer.RowBytes) + (x * 4), pixel, 0, 4);
        return frame.Format == Avalonia.Platform.PixelFormat.Bgra8888
            ? Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0])
            : Color.FromArgb(pixel[3], pixel[0], pixel[1], pixel[2]);
    }

    // A spectrogram of the given columns whose cells are the byte for each (column, row), shown in a window of 1000 by 500.
    private static (Window Window, GraphView View) ShowGrid(int columns, Func<int, int, byte> cell)
    {
        byte[] power = new byte[columns * MeasurementLimits.Rows];
        for (int c = 0; c < columns; c++)
        {
            for (int r = 0; r < MeasurementLimits.Rows; r++)
            {
                power[(c * MeasurementLimits.Rows) + r] = cell(c, r);
            }
        }

        var measurements = new StreamMeasurements
        {
            Status = MeasurementStatus.Complete,
            Samples = 2048L * columns,
            SampleRate = 44100,
            Channels = 1,
            ChannelsMeasured = 1,
            Spectrogram = new SpectrogramGrid { Columns = columns, HopsPerColumn = 1, HopSamples = 2048, Power = power },
        };
        var stream = new StreamInfo { Nodes = [], Codec = "FLAC", SampleRate = 44100, Samples = measurements.Samples, Measurements = measurements };
        var view = new GraphView { Graph = new SpectrogramGraph(stream, measurements) };
        var window = new Window { Width = 1000, Height = 500, Content = view };
        window.Show();
        Settle();
        return (window, view);
    }

    private static Color PixelOf(Window window, GraphView view, Point inView)
    {
        Avalonia.Media.Imaging.WriteableBitmap frame = window.CaptureRenderedFrame()!;
        return PixelAt(frame, view.TranslatePoint(inView, window)!.Value, window);
    }

    [AvaloniaFact]
    public void The_spectrogram_puts_low_frequencies_at_the_bottom()
    {
        // One band of rows (96 to 111, in the lower fifth of the frequencies) at full level, the rest with no data. A flipped axis lights the mirrored rows.
        (Window window, GraphView view) = ShowGrid(8, (_, row) => row is >= 96 and < 112 ? (byte)220 : (byte)0);
        Rect plot = view.AudioPlotArea()!.Value;
        double Y(int row) => plot.Bottom - ((row + 0.5) * plot.Height / MeasurementLimits.Rows);

        Color lit = PixelOf(window, view, new Point(plot.Left + (plot.Width * 0.3), Y(104)));
        Color mirrored = PixelOf(window, view, new Point(plot.Left + (plot.Width * 0.3), Y(MeasurementLimits.Rows - 1 - 104)));
        Assert.True(lit.R > 200 && lit.G > 200, $"the band is pale yellow, was {lit}");
        Assert.True(mirrored.R < 10 && mirrored.G < 10 && mirrored.B < 10, $"the mirrored position is empty, was {mirrored}");

        // Above the band and below it, the picture is black too.
        Assert.True(PixelOf(window, view, new Point(plot.Left + (plot.Width * 0.3), Y(150))) is { R: < 10 });
        Assert.True(PixelOf(window, view, new Point(plot.Left + (plot.Width * 0.3), Y(20))) is { R: < 10 });
        window.Close();
    }

    // The color bar runs through the ramp, its top color at 0 dB and its bottom one at -160 dB.
    [AvaloniaFact]
    public void The_color_bar_beside_the_spectrogram_shows_the_ramp()
    {
        (Window window, GraphView view) = ShowGrid(2, (_, _) => 0);
        Rect plot = view.AudioPlotArea()!.Value;
        double x = plot.Right + 17; // the middle of the bar, which begins 12 px from the plot and is 10 px wide
        foreach (int decibels in new[] { -4, -40, -80, -120, -156 })
        {
            Color expected = GraphView.RampColor((byte)(decibels + MeasurementLimits.GridOffset));
            Color drawn = PixelOf(window, view, new Point(x, plot.Top + (-decibels / 160.0 * plot.Height)));
            Assert.InRange(Math.Abs(expected.R - drawn.R) + Math.Abs(expected.G - drawn.G) + Math.Abs(expected.B - drawn.B), 0, 30);
        }

        window.Close();
    }

    [AvaloniaFact]
    public void A_spectrogram_with_few_columns_draws_blocks_not_a_fade()
    {
        // Two columns, the first at full level and the second empty, across 800 pixels: a smoothed picture would blend them over hundreds of pixels.
        (Window window, GraphView view) = ShowGrid(2, (column, _) => column == 0 ? (byte)220 : (byte)0);
        Rect plot = view.AudioPlotArea()!.Value;
        double middle = plot.Left + (plot.Width / 2);
        double y = plot.Center.Y;
        Color expected = GraphView.RampColor(220);
        Assert.Equal(expected, PixelOf(window, view, new Point(middle - 3, y)));
        Assert.Equal(expected, PixelOf(window, view, new Point(middle - 40, y)));
        Assert.True(PixelOf(window, view, new Point(middle + 3, y)) is { R: 0, G: 0, B: 0 });
        Assert.True(PixelOf(window, view, new Point(middle + 40, y)) is { R: 0, G: 0, B: 0 });
        window.Close();
    }

    [AvaloniaFact]
    public void Large_grids_draw_and_answer_the_pointer_within_the_bound_of_the_other_graphs()
    {
        const int columns = MeasurementLimits.MaxColumns;
        const int channels = 8;
        var random = new Random(7);
        byte[] power = new byte[columns * MeasurementLimits.Rows];
        for (int c = 0; c < columns; c++)
        {
            for (int r = 0; r < MeasurementLimits.Rows; r++)
            {
                power[(c * MeasurementLimits.Rows) + r] = (byte)Math.Clamp(200 - (r / 4) - random.Next(30), 1, 220);
            }
        }

        short[] minimum = [.. Enumerable.Range(0, channels * columns).Select(i => (short)-random.Next(32768))];
        short[] maximum = [.. Enumerable.Range(0, channels * columns).Select(i => (short)random.Next(32768))];
        short[] row = [.. Enumerable.Range(0, MeasurementLimits.Rows).Select(r => (short)(-200 - (r * 3)))];
        var measurements = new StreamMeasurements
        {
            Status = MeasurementStatus.Complete,
            Samples = 2048L * columns * 8,
            SampleRate = 44100,
            Channels = channels,
            ChannelsMeasured = channels,
            Spectrogram = new SpectrogramGrid { Columns = columns, HopsPerColumn = 8, HopSamples = 2048, Power = power },
            Waveform = new WaveformGrid { Columns = columns, Channels = channels, Minimum = minimum, Maximum = maximum },
            Spectrum = new SpectrumFigures
            {
                FftSize = 4096,
                Combined = row,
                PerChannel = [.. Enumerable.Range(0, channels).Select(_ => (ReadOnlyMemory<short>)row)],
                Cutoff = new SpectralCutoff { IsFound = true, Frequency = 16000, TransitionStart = 15800, StepFrequency = 15900, StepTenthsOfDb = 600, FramesShowing = 9, FramesWithSignal = 10 },
            },
        };
        var stream = new StreamInfo { Nodes = [], Codec = "FLAC", SampleRate = 44100, Samples = measurements.Samples, Measurements = measurements };

        foreach (AudioGraph graph in new AudioGraph[] { new SpectrogramGraph(stream, measurements), new WaveformGraph(stream, measurements), new SpectrumGraph(stream, measurements, GraphForm.PerChannel) })
        {
            var view = new GraphView { Graph = graph };
            var window = new Window { Width = 1000, Height = 500, Content = view };
            window.Show();
            UiPump.Until(() => true);

            var clock = Stopwatch.StartNew();
            for (int i = 0; i < 10; i++)
            {
                view.InvalidateVisual();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Assert.NotNull(window.CaptureRenderedFrame());
            }

            double perFrame = clock.Elapsed.TotalMilliseconds / 10;
            Assert.True(perFrame < 500, $"{graph.Title}: {perFrame} ms a frame");

            clock.Restart();
            for (int i = 0; i < 200; i++)
            {
                window.MouseMove(view.TranslatePoint(view.PointOfCell((i * 5) % columns % graph.Count, i % 512)!.Value, window)!.Value);
            }

            // The design's speed target for a pointer move is a quarter of a second, half the bound of a frame: a move draws one.
            Assert.True(clock.Elapsed.TotalMilliseconds / 200 < 250, $"{graph.Title}: {clock.Elapsed.TotalMilliseconds / 200} ms a move");
            window.Close();
        }
    }
}
