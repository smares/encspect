using Avalonia.Headless.XUnit;
using Encspect.Gui.ViewModels;
using Encspect.Gui.Views;
using Encspect.Host;

namespace Encspect.Gui.Tests;

// The Figures panel of a DSD stream converted for the measurements (docs/design/dsd-to-pcm.md, "As built"): the conversion as a line of its
// own and Ultrasonic Band Power, worded as the text report words them.
public class DsdPanelTests
{
    private static IReadOnlyList<MeasurementLine> FigureLines(DetailWindow window)
    {
        AudioPanelTests.Choose(window, "Figures");
        return Assert.IsType<FiguresGraph>(window.Graph.Graph).Lines;
    }

    [AvaloniaFact]
    public void A_converted_DSD_stream_has_the_conversion_and_the_ultrasonic_band_power_in_the_figures()
    {
        DetailWindow window = AudioPanelTests.Open(Fixtures.WavPack("external-dsd-64-modulator-2s.wv"), height: 1200);

        IReadOnlyList<MeasurementLine> lines = FigureLines(window);

        Assert.Equal(["Measured", "DSD Conversion"], lines.Take(2).Select(l => l.Name));
        Assert.Equal("converted from DSD64 to 176.4 kHz, passband to 80 kHz", lines[1].Text);
        Assert.Equal(MeasurementText.ConversionDescription, lines[1].Description);
        Assert.Equal(MeasurementText.ConversionTopic, lines[1].Topic);
        MeasurementLine ultrasonic = Assert.Single(lines, l => l.Name == "Ultrasonic Band Power");
        Assert.Matches(@"^20 to 40 kHz -\d+\.\d dB .*, 40 to 80 kHz -\d+\.\d dB ", ultrasonic.Text);
        ScreenshotTests.Save(window, "dsd-figures.png");
        window.Close();
    }

    [AvaloniaFact]
    public void A_stream_that_is_not_DSD_has_neither()
    {
        DetailWindow window = AudioPanelTests.Open(Fixtures.Measurement("lossy-lame-v2.flac"));

        IReadOnlyList<MeasurementLine> lines = FigureLines(window);

        Assert.Contains(lines, l => l.Name == "Spectral Cutoff");
        Assert.DoesNotContain(lines, l => l.Figure is MeasurementFigure.Conversion or MeasurementFigure.UltrasonicBandPower);
        window.Close();
    }
}
