using Avalonia;

namespace Encspect.Gui;

internal static class Program
{
    // Files and folders named on the command line are opened as if dropped onto the window.
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is [SelfCheck.Argument, .. var files])
        {
            return SelfCheck.Run(files);
        }

        Views.UnhandledErrors.InstallForProcess();
        bool isSetUp = false;
        try
        {
            return BuildAvaloniaApp().AfterSetup(_ => isSetUp = true).StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex) when (!isSetUp)
        {
            // The backend could not connect to its display; the runtime's own report of it is a
            // stack trace and an abort.
            if (MissingLibrary(ex) is { } library)
            {
                Console.Error.WriteLine($"encspect-gui: a native library could not be loaded ({library}); the libraries stay in the program's folder, next to encspect-gui.");
                return 1;
            }

            Console.Error.WriteLine($"encspect-gui: the {PlatformBackend.Requested()} windowing backend could not start ({ex.Message}); check {PlatformBackend.Variable} (x11 or wayland), WAYLAND_DISPLAY and DISPLAY.");
            return 1;
        }
    }

    // The message of the first exception in the chain that says a native library did not load: it names the library.
    internal static string? MissingLibrary(Exception? ex)
    {
        for (; ex is not null; ex = ex.InnerException)
        {
            if (ex is DllNotFoundException or BadImageFormatException)
            {
                return ex.Message.Trim();
            }
        }

        return null;
    }

    public static AppBuilder BuildAvaloniaApp() => PlatformBackend.Configure(AppBuilder.Configure<App>(), Environment.GetEnvironmentVariable(PlatformBackend.Variable)).LogToTrace();
}
