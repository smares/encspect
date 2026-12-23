using Avalonia.Headless.XUnit;
using Encspect.Gui.ViewModels;

namespace Encspect.Gui.Tests;

public class StatedLevelsViewTests
{
    [AvaloniaFact]
    public void What_a_file_states_is_shown_before_anything_is_measured()
    {
        Views.DetailWindow window = AudioPanelTests.Open(Fixtures.Wav("built-bext-v2-loudness.wav"), decode: false);

        Assert.StartsWith("Stated: Integrated Loudness -23.00 LUFS \u00b7 ", window.Model.StatedSummaryText, StringComparison.Ordinal);
        Assert.Contains("bext", window.Model.StatedHoverText, StringComparison.Ordinal);
        GraphChoice figures = window.Model.Graphs.Choices.Single(c => c.Title == "Figures");
        FiguresGraph graph = Assert.IsType<FiguresGraph>(figures.Forms[0].Graph);
        Assert.False(graph.IsMeasured);
        Assert.Equal("Stated", graph.Lines[0].Name);
        window.Close();
    }
}
