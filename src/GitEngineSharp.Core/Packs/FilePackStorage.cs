using GitEngineSharp.Files;
using Microsoft.Win32.SafeHandles;

namespace GitEngineSharp.Packs;

/// <summary>A pack in a file. Several threads can read it.</summary>
internal sealed class FilePackStorage : IPackStorage, IDisposable
{
    private readonly FileStream _file;
    private readonly SafeFileHandle _handle;

    private FilePackStorage(FileStream file)
    {
        // The stream is only used to open the file.
        _file = file;
        _handle = file.SafeFileHandle;
        Length = file.Length;
    }

    public long Length { get; private set; }

    /// <summary>Opens a pack, only to read it. Another program can still delete it.</summary>
    public static FilePackStorage Open(string path) =>
        new(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, bufferSize: 0, FileOptions.RandomAccess));

    /// <summary>Creates a pack, which no one can change once it is closed.</summary>
    public static FilePackStorage Create(string path) => new(ReadOnlyFile.Create(path));

    public int Read(long offset, Span<byte> destination)
    {
        var total = 0;
        while (total < destination.Length && offset < Length)
        {
            var read = RandomAccess.Read(_handle, destination[total..], offset + total);
            if (read == 0)
            {
                break;
            }

            total += read;
        }

        return total;
    }

    public void Append(ReadOnlySpan<byte> data)
    {
        RandomAccess.Write(_handle, data, Length);
        Length += data.Length;
    }

    public void Overwrite(long offset, ReadOnlySpan<byte> data)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(offset + data.Length, Length);
        RandomAccess.Write(_handle, data, offset);
    }

    public void Truncate(long length)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, Length);
        RandomAccess.SetLength(_handle, length);
        Length = length;
    }

    /// <summary>Waits until the disk has really written the file.</summary>
    public void Flush() => RandomAccess.FlushToDisk(_handle);

    public void Dispose() => _file.Dispose();
}
