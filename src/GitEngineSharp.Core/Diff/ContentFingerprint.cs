namespace GitEngineSharp.Diff;

/// <summary>
/// What a content is made of, whatever the order: the hashes of its pieces, with the number of bytes that have each of them. A piece is
/// a line, or 64 bytes of a longer one. It is usually smaller than the content, and compares much faster.
/// </summary>
/// <remarks>
/// The similarity is that of Git, except that Git mixes up some different pieces: its hashes are shorter. Here, this only
/// happens to a few pieces out of 10,000, in contents that have millions of them.
/// </remarks>
internal sealed class ContentFingerprint
{
    /// <summary>The highest similarity.</summary>
    public const int MaxScore = 60_000;

    /// <summary>The largest content. A number of bytes thus fits in the lower bits of an entry.</summary>
    public const int MaxContentLength = 512 * 1024 * 1024;

    private const int MaxPieceLength = 64;
    private const int InitialCapacity = 1024;

    // An entry is a hash, then the total length of its pieces. This is compact, and sorting numbers is fast.
    private const int LengthBits = 30;
    private const ulong LengthMask = (1UL << LengthBits) - 1;

    /// <summary>How many bytes are read before cancellation is checked.</summary>
    private const int BlockLength = 1024 * 1024;

    // The FNV-1a function.
    private const ulong FirstState = 0xCBF29CE4_84222325;
    private const ulong Multiplier = 0x100_000001B3;

    private readonly int _contentLength;

    /// <summary>One entry for each hash, sorted.</summary>
    private readonly ulong[] _entries;

    private ContentFingerprint(int contentLength, ulong[] entries)
    {
        _contentLength = contentLength;
        _entries = entries;
    }

    /// <summary>The memory that it takes, in bytes.</summary>
    public long Size => 64 + (8L * _entries.Length);

    /// <exception cref="ArgumentException">The content is larger than <see cref="MaxContentLength"/>.</exception>
    public static ContentFingerprint Create(ReadOnlySpan<byte> content, CancellationToken cancellationToken)
    {
        if (content.Length > MaxContentLength)
        {
            throw new ArgumentException("The content is too large.", nameof(content));
        }

        // There cannot be more pieces than that.
        var maxCount = content.Count((byte)'\n') + (content.Length / MaxPieceLength) + 1;
        var entries = new ulong[Math.Min(maxCount, InitialCapacity)];
        var count = 0;
        var ignoresCarriageReturns = !GitTextDiff.IsBinary(content);
        var state = FirstState;
        var length = 0;
        for (var i = 0; i < content.Length; i++)
        {
            if (i % BlockLength == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var value = content[i];
            if (value != '\r' || !ignoresCarriageReturns || i + 1 == content.Length || content[i + 1] != '\n')
            {
                state = unchecked((state ^ value) * Multiplier);
                length++;
            }

            // Git before version 2.44 ignored the last line if it had no line feed.
            if (length == MaxPieceLength || value == '\n' || (i == content.Length - 1 && length > 0))
            {
                if (count == entries.Length)
                {
                    count = Merge(entries);
                    if (count > entries.Length / 2)
                    {
                        Array.Resize(ref entries, (int)Math.Min(maxCount, entries.Length * 2L));
                    }
                }

                entries[count++] = ((state ^ (state >> (64 - LengthBits))) << LengthBits) | (uint)length;
                state = FirstState;
                length = 0;
            }
        }

        count = Merge(entries.AsSpan(0, count));
        Array.Resize(ref entries, count);
        return new ContentFingerprint(content.Length, entries);
    }

    /// <summary>Whether two sizes are close enough for the similarity to reach a minimum.</summary>
    public static bool CanReach(long leftLength, long rightLength, int minimumScore)
    {
        var (smaller, larger) = (Math.Min(leftLength, rightLength), Math.Max(leftLength, rightLength));
        return smaller > 0 && (UInt128)smaller * MaxScore >= (UInt128)larger * (uint)minimumScore;
    }

    /// <summary>The part of the larger content that is also in the other one, or 0 if it cannot reach the minimum.</summary>
    /// <returns>A number up to <see cref="MaxScore"/>.</returns>
    public static int Compare(ContentFingerprint left, ContentFingerprint right, int minimumScore)
    {
        if (!CanReach(left._contentLength, right._contentLength, minimumScore))
        {
            return 0;
        }

        var common = 0L;
        var (x, y) = (left._entries, right._entries);
        for (int i = 0, j = 0; i < x.Length && j < y.Length;)
        {
            var order = (x[i] >> LengthBits).CompareTo(y[j] >> LengthBits);
            if (order == 0)
            {
                common += (long)Math.Min(x[i] & LengthMask, y[j] & LengthMask);
            }

            i += order <= 0 ? 1 : 0;
            j += order >= 0 ? 1 : 0;
        }

        return (int)(common * MaxScore / Math.Max(left._contentLength, right._contentLength));
    }

    /// <summary>Sorts entries, and gathers at the start those that have the same hash.</summary>
    /// <returns>The number of different hashes.</returns>
    private static int Merge(Span<ulong> entries)
    {
        entries.Sort();
        var count = 0;
        foreach (var entry in entries)
        {
            if (count > 0 && (entries[count - 1] ^ entry) <= LengthMask)
            {
                entries[count - 1] += entry & LengthMask;
            }
            else
            {
                entries[count++] = entry;
            }
        }

        return count;
    }
}
