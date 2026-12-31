namespace GitEngineSharp.Features;

/// <summary>The small text that Git LFS stores in Git in place of a file.</summary>
internal static class LfsPointer
{
    /// <summary>The specification limits pointers to this size.</summary>
    private const int MaxLength = 1024;

    /// <summary>Whether a content is a pointer, according to its first line. The rest is not checked.</summary>
    public static bool IsPointer(ReadOnlySpan<byte> content) =>
        content.Length < MaxLength && content.StartsWith("version https://git-lfs.github.com/spec/"u8);
}
