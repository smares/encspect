namespace Encspect.Gui.Tests;

public class SelfCheckTests
{
    [Fact]
    public void Windows_requires_ANGLE_and_macOS_requires_Avalonia_Native_and_Linux_needs_no_library()
    {
        Assert.Equal(("av_libGLESv2.dll", true), Pair(SelfCheck.PlatformLibrary(true, false)));
        Assert.Equal(("libAvaloniaNative", true), Pair(SelfCheck.PlatformLibrary(false, true)));
        Assert.Equal((null, false), Pair(SelfCheck.PlatformLibrary(false, false)));
    }

    private static (string?, bool) Pair((string? Library, System.Reflection.Assembly? Assembly, bool IsRequired) found) => (found.Library, found.IsRequired);

    [Fact]
    public void A_library_that_did_not_load_is_named_from_anywhere_in_the_exception_chain()
    {
        var inner = new DllNotFoundException("Unable to load shared library 'libSkiaSharp' or one of its dependencies.");
        var outer = new TypeInitializationException("SkiaSharp.SKImageInfo", inner);

        Assert.Contains("libSkiaSharp", Program.MissingLibrary(outer));
        Assert.Null(Program.MissingLibrary(new InvalidOperationException("no display")));
    }
}
