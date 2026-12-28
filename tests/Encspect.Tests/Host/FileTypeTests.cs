using System.Diagnostics;
using Encspect.Host;

namespace Encspect.Tests.Host;

public class FileTypeTests
{
    // FileType.Open opens with O_NONBLOCK on Unix; .NET 11 reads a handle that still has the flag without offsets.
    [Fact]
    public void ARegularFileIsReadAtTheOffsetsAskedFor()
    {
        using var folder = new TempFolder();
        byte[] content = new byte[100_000];
        new Random(1).NextBytes(content);
        File.WriteAllBytes(folder["file.bin"], content);

        using FileStream stream = FileType.Open(folder["file.bin"], out string? notRegular)!;

        Assert.Null(notRegular);
        Assert.False(stream.SafeFileHandle.IsAsync);
        byte[] read = new byte[16];
        foreach (int offset in new[] { 0, 50_000, 3, 99_984, 8_192, 0 })
        {
            stream.Position = offset;
            stream.ReadExactly(read);
            Assert.Equal(content[offset..(offset + read.Length)], read);

            Assert.Equal(read.Length, RandomAccess.Read(stream.SafeFileHandle, read, offset));
            Assert.Equal(content[offset..(offset + read.Length)], read);
        }
    }

    // A file whose reads answer EAGAIN is reported at once. Such a file needs a kernel file that
    // only root can open, so a library compiled here and preloaded into the CLI answers it for one
    // empty file. Without FileType's own read(2), .NET 11 tries the read forever.
    [Fact]
    public async Task AFileThatIsNeverReadyIsReportedAndNotWaitedFor()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        using var folder = new TempFolder();
        File.WriteAllText(folder["stall.c"], NeverReady);
        Assert.True(TempFolder.Exec("cc", "-shared", "-fPIC", "-o", folder["stall.so"], folder["stall.c"], "-ldl"), "cc failed");
        File.WriteAllBytes(folder["never-ready.bin"], []);
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "encspect.dll"));
        start.ArgumentList.Add(folder["never-ready.bin"]);
        start.Environment["LD_PRELOAD"] = folder["stall.so"];
        start.Environment["NEVER_READY"] = folder["never-ready.bin"];

        using Process process = Process.Start(start)!;
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(TimeSpan.FromSeconds(60)))
        {
            process.Kill();
            Assert.Fail("The read was still being tried after 60 s.");
        }

        Assert.Contains("a file that cannot be read like a regular file", await output + await error);
    }

    private const string NeverReady = """
        #define _GNU_SOURCE
        #include <dlfcn.h>
        #include <errno.h>
        #include <stdlib.h>
        #include <sys/stat.h>
        #include <unistd.h>

        static int never_ready(int descriptor)
        {
            const char *name = getenv("NEVER_READY");
            struct stat named, open;
            return name && stat(name, &named) == 0 && fstat(descriptor, &open) == 0
                && named.st_dev == open.st_dev && named.st_ino == open.st_ino;
        }

        ssize_t read(int descriptor, void *buffer, size_t count)
        {
            if (never_ready(descriptor)) { errno = EAGAIN; return -1; }
            return ((ssize_t (*)(int, void *, size_t))dlsym(RTLD_NEXT, "read"))(descriptor, buffer, count);
        }

        ssize_t pread(int descriptor, void *buffer, size_t count, off_t offset)
        {
            if (never_ready(descriptor)) { errno = EAGAIN; return -1; }
            return ((ssize_t (*)(int, void *, size_t, off_t))dlsym(RTLD_NEXT, "pread"))(descriptor, buffer, count, offset);
        }

        ssize_t pread64(int descriptor, void *buffer, size_t count, off64_t offset)
        {
            if (never_ready(descriptor)) { errno = EAGAIN; return -1; }
            return ((ssize_t (*)(int, void *, size_t, off64_t))dlsym(RTLD_NEXT, "pread64"))(descriptor, buffer, count, offset);
        }
        """;
}
