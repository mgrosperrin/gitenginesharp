namespace GitEngineSharp.Staging;

/// <summary>What the reader and the writer of the index have in common.</summary>
internal static class IndexFormat
{
    public const int HeaderLength = 12;

    public const int ExtensionHeaderLength = 8;

    /// <summary>The size of the properties of an entry: what comes before its ID.</summary>
    public const int PropertiesLength = 40;

    public const int StageShift = 12;

    public const int MinVersion = 2;

    /// <summary>The first version in which an entry can have more flags.</summary>
    public const int ExtendedVersion = 3;

    /// <summary>The version in which paths are compressed.</summary>
    public const int CompressedVersion = 4;

    public static ReadOnlySpan<byte> Signature => "DIRC"u8;

    public static ReadOnlySpan<byte> CacheTree => "TREE"u8;

    public static ReadOnlySpan<byte> ResolveUndo => "REUC"u8;

    /// <summary>Entries are aligned, with at least one zero after the path, except in the compressed version.</summary>
    /// <param name="length">The size of the entry, with its path.</param>
    public static int GetPaddedLength(int length) => (length + 8) & ~7;
}
