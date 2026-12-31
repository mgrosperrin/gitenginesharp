using System.Text;

namespace GitEngineSharp.Staging;

/// <summary>
/// The properties of a file when its content was last known to match the index. As long as they do not change, the content does not have
/// to be read again. Everything is truncated to 32 bits, as in the index.
/// </summary>
/// <remarks>
/// <para>
/// On Unix, .NET gives neither the inode, the owner nor the time of the last change of the metadata, which are left at zero. Git then
/// finds a difference and compares the content of the file: "git status" gives the right result, only slower the first time, because it
/// also stores the missing properties. "git diff-files" lists the file until then, as after "git read-tree". Git does not look at these
/// properties if "core.checkStat" is "minimal".
/// </para>
/// <para>
/// Any guess would be as safe, since Git would find the same difference, but useless: the inode cannot be guessed. On Windows, Git itself
/// stores zeros, and the time of the creation of the file: nothing is missing.
/// </para>
/// </remarks>
internal readonly record struct FileStamp
{
    public uint ChangeSeconds { get; init; }

    public uint ChangeNanoseconds { get; init; }

    public uint ModificationSeconds { get; init; }

    public uint ModificationNanoseconds { get; init; }

    public uint Device { get; init; }

    public uint Inode { get; init; }

    public uint UserId { get; init; }

    public uint GroupId { get; init; }

    /// <summary>The size, or zero if the content must be compared whatever the other properties are: that of a link can be unknown.</summary>
    public uint Size { get; init; }

    /// <summary>Reads the properties of a file, which must exist. A symbolic link is not followed.</summary>
    /// <param name="file">The file.</param>
    /// <param name="mode">What it is.</param>
    public static FileStamp Create(FileInfo file, GitFileMode mode)
    {
        var (seconds, nanoseconds) = Split(file.LastWriteTimeUtc);
        var stamp = new FileStamp
        {
            ModificationSeconds = seconds,
            ModificationNanoseconds = nanoseconds,
            Size = TruncateSize(GetLength(file, mode)),
        };
        if (OperatingSystem.IsWindows())
        {
            (seconds, nanoseconds) = Split(file.CreationTimeUtc);
            stamp = stamp with { ChangeSeconds = seconds, ChangeNanoseconds = nanoseconds };
        }

        return stamp;
    }

    /// <summary>The seconds since 1970, and the rest.</summary>
    public static (uint Seconds, uint Nanoseconds) Split(DateTime time)
    {
        var ticks = (time - DateTime.UnixEpoch).Ticks;
        var rest = ((ticks % TimeSpan.TicksPerSecond) + TimeSpan.TicksPerSecond) % TimeSpan.TicksPerSecond;
        return (unchecked((uint)((ticks - rest) / TimeSpan.TicksPerSecond)), (uint)(rest * TimeSpan.NanosecondsPerTick));
    }

    /// <summary>Like Git, avoids zero, which has a special meaning, for a file whose size is a multiple of 4 GiB.</summary>
    public static uint TruncateSize(long length)
    {
        var size = unchecked((uint)length);
        return size == 0 && length != 0 ? 0x80000000 : size;
    }

    private static long GetLength(FileInfo file, GitFileMode mode)
    {
        // Git uses the size of the target. .NET gives none on Windows, nor for a link to a directory.
        if (mode == GitFileMode.SymbolicLink && file.LinkTarget is { } target)
        {
            // Bytes that are not valid UTF-8 were replaced, and their number is lost.
            return target.Contains('\uFFFD', StringComparison.Ordinal) ? 0 : Encoding.UTF8.GetByteCount(target);
        }

        return mode == GitFileMode.Directory ? 0 : file.Length;
    }
}
