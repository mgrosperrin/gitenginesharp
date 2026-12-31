using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace GitEngineSharp;

/// <summary>The identifier of a Git object: the hash of its type, size and content.</summary>
/// <remarks>The default value is the SHA-1 null ID, which Git uses to mean "no object".</remarks>
public readonly struct ObjectId : IEquatable<ObjectId>, IComparable<ObjectId>
{
    internal const int MaxByteLength = 32;
    private const int Sha1ByteLength = 20;
    private const int Sha256ByteLength = 32;

    // The bytes in big-endian order, so that comparing the numbers compares the bytes. SHA-1 IDs are padded with zeros.
    private readonly ulong _part0;
    private readonly ulong _part1;
    private readonly ulong _part2;
    private readonly ulong _part3;

    /// <summary>Creates an ID from its raw bytes.</summary>
    /// <param name="bytes">20 bytes for SHA-1 or 32 bytes for SHA-256.</param>
    /// <exception cref="ArgumentException">The length matches no algorithm.</exception>
    public ObjectId(ReadOnlySpan<byte> bytes)
    {
        Algorithm = bytes.Length switch
        {
            Sha1ByteLength => GitHashAlgorithm.Sha1,
            Sha256ByteLength => GitHashAlgorithm.Sha256,
            _ => throw new ArgumentException("An object ID has 20 bytes (SHA-1) or 32 bytes (SHA-256).", nameof(bytes)),
        };

        Span<byte> padded = stackalloc byte[MaxByteLength];
        padded.Clear();
        bytes.CopyTo(padded);
        _part0 = BinaryPrimitives.ReadUInt64BigEndian(padded);
        _part1 = BinaryPrimitives.ReadUInt64BigEndian(padded[8..]);
        _part2 = BinaryPrimitives.ReadUInt64BigEndian(padded[16..]);
        _part3 = BinaryPrimitives.ReadUInt64BigEndian(padded[24..]);
    }

    /// <summary>The algorithm that produced the ID.</summary>
    public GitHashAlgorithm Algorithm { get; }

    /// <summary>The number of raw bytes: 20 or 32.</summary>
    public int ByteLength => GetByteLength(Algorithm);

    /// <summary>Whether all the bytes are zero, which Git uses to mean "no object".</summary>
    public bool IsNull => (_part0 | _part1 | _part2 | _part3) == 0;

    /// <summary>Returns the null ID of an algorithm.</summary>
    /// <param name="algorithm">The algorithm.</param>
    /// <returns>An ID made of zeros.</returns>
    public static ObjectId Null(GitHashAlgorithm algorithm)
    {
        Span<byte> bytes = stackalloc byte[GetByteLength(algorithm)];
        bytes.Clear();
        return new ObjectId(bytes);
    }

    /// <summary>Reads an ID written in full in hexadecimal.</summary>
    /// <param name="hex">40 digits for SHA-1 or 64 digits for SHA-256, in either case.</param>
    /// <returns>The ID.</returns>
    /// <exception cref="FormatException">The text is not a full object ID.</exception>
    public static ObjectId Parse(ReadOnlySpan<char> hex) =>
        TryParse(hex, out var id) ? id : throw new FormatException("The text is not a full object ID in hexadecimal.");

    /// <summary>Reads an ID written in full in hexadecimal.</summary>
    /// <param name="hex">40 digits for SHA-1 or 64 digits for SHA-256, in either case.</param>
    /// <param name="id">The ID, or the default value on failure.</param>
    /// <returns>Whether the text is a full object ID.</returns>
    public static bool TryParse(ReadOnlySpan<char> hex, out ObjectId id)
    {
        Span<byte> bytes = stackalloc byte[MaxByteLength];
        if (IsHexLength(hex.Length)
            && Convert.FromHexString(hex, bytes, out _, out var written) == OperationStatus.Done)
        {
            id = new ObjectId(bytes[..written]);
            return true;
        }

        id = default;
        return false;
    }

    /// <summary>Reads an ID written in full in hexadecimal, as ASCII bytes.</summary>
    /// <param name="hex">40 digits for SHA-1 or 64 digits for SHA-256, in either case.</param>
    /// <param name="id">The ID, or the default value on failure.</param>
    /// <returns>Whether the text is a full object ID.</returns>
    public static bool TryParse(ReadOnlySpan<byte> hex, out ObjectId id)
    {
        Span<byte> bytes = stackalloc byte[MaxByteLength];
        if (IsHexLength(hex.Length)
            && Convert.FromHexString(hex, bytes, out _, out var written) == OperationStatus.Done)
        {
            id = new ObjectId(bytes[..written]);
            return true;
        }

        id = default;
        return false;
    }

    /// <summary>Writes the raw bytes of the ID.</summary>
    /// <param name="destination">At least <see cref="ByteLength"/> bytes.</param>
    /// <exception cref="ArgumentException">The destination is too small.</exception>
    public void CopyTo(Span<byte> destination)
    {
        Span<byte> bytes = stackalloc byte[MaxByteLength];
        BinaryPrimitives.WriteUInt64BigEndian(bytes, _part0);
        BinaryPrimitives.WriteUInt64BigEndian(bytes[8..], _part1);
        BinaryPrimitives.WriteUInt64BigEndian(bytes[16..], _part2);
        BinaryPrimitives.WriteUInt64BigEndian(bytes[24..], _part3);
        bytes[..ByteLength].CopyTo(destination);
    }

    /// <summary>Writes the ID in lowercase hexadecimal, as ASCII bytes.</summary>
    /// <param name="destination">At least twice <see cref="ByteLength"/> bytes.</param>
    /// <exception cref="ArgumentException">The destination is too small.</exception>
    public void CopyHexTo(Span<byte> destination)
    {
        Span<byte> bytes = stackalloc byte[ByteLength];
        CopyTo(bytes);
        if (!Convert.TryToHexStringLower(bytes, destination, out _))
        {
            throw new ArgumentException("The destination is too small.", nameof(destination));
        }
    }

    /// <summary>Returns the ID in lowercase hexadecimal.</summary>
    /// <returns>40 or 64 digits.</returns>
    public override string ToString()
    {
        Span<byte> bytes = stackalloc byte[ByteLength];
        CopyTo(bytes);
        return Convert.ToHexStringLower(bytes);
    }

    /// <inheritdoc/>
    public bool Equals(ObjectId other) =>
        _part0 == other._part0
        && _part1 == other._part1
        && _part2 == other._part2
        && _part3 == other._part3
        && Algorithm == other.Algorithm;

    /// <inheritdoc/>
    public override bool Equals([NotNullWhen(true)] object? obj) => obj is ObjectId other && Equals(other);

    /// <inheritdoc/>
    /// <remarks>
    /// IDs come from repositories and servers, which could choose them to flood a hash table.
    /// The hash of strings is the one that .NET designed against this attack, unlike <see cref="HashCode"/>.
    /// </remarks>
    public override int GetHashCode()
    {
        ReadOnlySpan<ulong> parts = [_part0, _part1, _part2, _part3];
        return string.GetHashCode(MemoryMarshal.Cast<ulong, char>(parts));
    }

    /// <summary>Compares the bytes of two IDs, as Git does to sort them. SHA-1 IDs come before SHA-256 IDs.</summary>
    /// <param name="other">The other ID.</param>
    /// <returns>A negative number, zero or a positive number.</returns>
    public int CompareTo(ObjectId other)
    {
        var result = Algorithm.CompareTo(other.Algorithm);
        result = result != 0 ? result : _part0.CompareTo(other._part0);
        result = result != 0 ? result : _part1.CompareTo(other._part1);
        result = result != 0 ? result : _part2.CompareTo(other._part2);
        return result != 0 ? result : _part3.CompareTo(other._part3);
    }

    /// <summary>Whether two IDs are equal.</summary>
    public static bool operator ==(ObjectId left, ObjectId right) => left.Equals(right);

    /// <summary>Whether two IDs differ.</summary>
    public static bool operator !=(ObjectId left, ObjectId right) => !left.Equals(right);

    /// <summary>Whether an ID sorts before another.</summary>
    public static bool operator <(ObjectId left, ObjectId right) => left.CompareTo(right) < 0;

    /// <summary>Whether an ID sorts before another or equals it.</summary>
    public static bool operator <=(ObjectId left, ObjectId right) => left.CompareTo(right) <= 0;

    /// <summary>Whether an ID sorts after another.</summary>
    public static bool operator >(ObjectId left, ObjectId right) => left.CompareTo(right) > 0;

    /// <summary>Whether an ID sorts after another or equals it.</summary>
    public static bool operator >=(ObjectId left, ObjectId right) => left.CompareTo(right) >= 0;

    internal static int GetByteLength(GitHashAlgorithm algorithm) => algorithm switch
    {
        GitHashAlgorithm.Sha1 => Sha1ByteLength,
        GitHashAlgorithm.Sha256 => Sha256ByteLength,
        _ => throw new ArgumentOutOfRangeException(nameof(algorithm)),
    };

    private static bool IsHexLength(int length) => length is 2 * Sha1ByteLength or 2 * Sha256ByteLength;
}
