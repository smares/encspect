using Encspect.Host;

namespace Encspect.Gui.ViewModels;

// Writes an export to a file without ever leaving half of one.
internal static class ExportFile
{
    // Writes to a temporary file next to the target, which then replaces it, so a failed export leaves no half-written file. A target that exists and is
    // not a regular file, such as a device, is written directly.
    public static void Write(string path, Action<Stream> write)
    {
        string target = Path.GetFullPath(path);
        if (!IsRegularOrMissing(target))
        {
            using var direct = new FileStream(target, FileMode.Open, FileAccess.Write);
            write(direct);
            return;
        }

        string temporary = Path.Join(Path.GetDirectoryName(target), $".{Path.GetFileName(target)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                write(output);
            }

            File.Move(temporary, target, overwrite: true);
        }
        catch
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
            }

            throw;
        }
    }

    private static bool IsRegularOrMissing(string path)
    {
        if (!File.Exists(path))
        {
            return true;
        }

        try
        {
            using FileStream? stream = FileType.Open(path, out string? notRegular);
            return notRegular is null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }
}
