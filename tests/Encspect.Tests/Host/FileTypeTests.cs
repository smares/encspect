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
}
