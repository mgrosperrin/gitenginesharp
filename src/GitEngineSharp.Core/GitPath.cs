using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text;

namespace GitEngineSharp;

/// <summary>A path or file name as Git stores it: bytes, usually UTF-8, with "/" between directories.</summary>
/// <remarks>
/// Git does not require names to be valid UTF-8. The bytes are always preserved,
/// but <see cref="ToString"/> replaces those that cannot be decoded.
/// </remarks>
public readonly struct GitPath : IEquatable<GitPath>, IComparable<GitPath>
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly ReadOnlyMemory<byte> _bytes;

    /// <summary>Creates a path from its bytes.</summary>
    /// <param name="bytes">The path. It must not change afterwards.</param>
    public GitPath(ReadOnlyMemory<byte> bytes) => _bytes = bytes;

    /// <summary>Creates a path from a text, encoded in UTF-8.</summary>
    /// <param name="path">The path, with "/" between directories.</param>
    /// <exception cref="ArgumentException">The text is not valid Unicode.</exception>
    public GitPath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        _bytes = StrictUtf8.GetBytes(path);
    }

    /// <summary>The bytes of the path.</summary>
    public ReadOnlySpan<byte> Bytes => _bytes.Span;

    /// <summary>Whether the path has no byte.</summary>
    public bool IsEmpty => _bytes.IsEmpty;

    internal ReadOnlyMemory<byte> Memory => _bytes;

    /// <summary>The path without its directories.</summary>
    internal GitPath GetName() => new(_bytes[(Bytes.LastIndexOf((byte)'/') + 1)..]);

    /// <summary>The path of the directory that contains it, or an empty path at the root.</summary>
    internal GitPath GetDirectory() => new(_bytes[..Math.Max(0, Bytes.LastIndexOf((byte)'/'))]);

    /// <summary>Converts a text to a path, encoded in UTF-8.</summary>
    /// <param name="path">The path, with "/" between directories.</param>
    public static implicit operator GitPath(string path) => new(path);

    /// <summary>Converts a text to a path, encoded in UTF-8.</summary>
    /// <param name="path">The path, with "/" between directories.</param>
    /// <returns>The path.</returns>
    public static GitPath FromString(string path) => new(path);

    /// <summary>Whether two paths have the same bytes.</summary>
    public static bool operator ==(GitPath left, GitPath right) => left.Equals(right);

    /// <summary>Whether two paths have different bytes.</summary>
    public static bool operator !=(GitPath left, GitPath right) => !left.Equals(right);

    /// <summary>Whether a path sorts before another.</summary>
    public static bool operator <(GitPath left, GitPath right) => left.CompareTo(right) < 0;

    /// <summary>Whether a path sorts before another or equals it.</summary>
    public static bool operator <=(GitPath left, GitPath right) => left.CompareTo(right) <= 0;

    /// <summary>Whether a path sorts after another.</summary>
    public static bool operator >(GitPath left, GitPath right) => left.CompareTo(right) > 0;

    /// <summary>Whether a path sorts after another or equals it.</summary>
    public static bool operator >=(GitPath left, GitPath right) => left.CompareTo(right) >= 0;

    /// <summary>Compares the bytes of two paths.</summary>
    /// <param name="other">The other path.</param>
    /// <returns>A negative number, zero or a positive number.</returns>
    public int CompareTo(GitPath other) => Bytes.SequenceCompareTo(other.Bytes);

    /// <inheritdoc/>
    public bool Equals(GitPath other) => Bytes.SequenceEqual(other.Bytes);

    /// <inheritdoc/>
    public override bool Equals([NotNullWhen(true)] object? obj) => obj is GitPath other && Equals(other);

    /// <inheritdoc/>
    /// <remarks>Uses the hash of strings, designed against chosen values that flood a hash table.</remarks>
    public override int GetHashCode()
    {
        var hash = string.GetHashCode(MemoryMarshal.Cast<byte, char>(Bytes));
        return int.IsOddInteger(Bytes.Length) ? HashCode.Combine(hash, Bytes[^1]) : hash;
    }

    /// <summary>Decodes the path from UTF-8, replacing invalid bytes.</summary>
    /// <returns>The path as a text.</returns>
    public override string ToString() => Encoding.UTF8.GetString(Bytes);
}
