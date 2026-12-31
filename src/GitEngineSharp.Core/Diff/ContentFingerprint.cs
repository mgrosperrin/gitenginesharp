namespace GitEngineSharp.Diff;

/// <summary>
/// What a content is made of, whatever the order: the hashes of its pieces, with the number of bytes that have each of them. A piece is
/// a line, or 64 bytes of a longer one. It is smaller than the content, and compares much faster.
/// </summary>
/// <remarks>
/// The similarity is that of Git, except that Git mixes up some different pieces: its hashes are shorter. With 64 bits, this does not
/// happen in practice.
/// </remarks>
internal sealed class ContentFingerprint
{
    /// <summary>The highest similarity.</summary>
    public const int MaxScore = 60_000;

    private const int MaxPieceLength = 64;

    // The FNV-1a function.
    private const ulong FirstState = 0xCBF29CE4_84222325;
    private const ulong Multiplier = 0x100_000001B3;

    private readonly int _contentLength;

    /// <summary>The different hashes, sorted.</summary>
    private readonly ulong[] _hashes;

    /// <summary>For each hash, the total length of its pieces.</summary>
    private readonly int[] _lengths;

    private ContentFingerprint(int contentLength, ulong[] hashes, int[] lengths)
    {
        _contentLength = contentLength;
        _hashes = hashes;
        _lengths = lengths;
    }

    /// <summary>The memory that it takes, in bytes.</summary>
    public long Size => 64 + (12L * _hashes.Length);

    public static ContentFingerprint Create(ReadOnlySpan<byte> content)
    {
        var lengths = new Dictionary<ulong, int>();
        var ignoresCarriageReturns = !GitTextDiff.IsBinary(content);
        var state = FirstState;
        var length = 0;
        for (var i = 0; i < content.Length; i++)
        {
            var value = content[i];
            if (value == '\r' && ignoresCarriageReturns && i + 1 < content.Length && content[i + 1] == '\n')
            {
                continue;
            }

            state = unchecked((state ^ value) * Multiplier);
            length++;
            if (length == MaxPieceLength || value == '\n')
            {
                EndPiece();
            }
        }

        // Git before version 2.44 ignored the last line if it had no line feed.
        if (length > 0)
        {
            EndPiece();
        }

        ulong[] hashes = [.. lengths.Keys];
        int[] totals = [.. lengths.Values];
        Array.Sort(hashes, totals);
        return new ContentFingerprint(content.Length, hashes, totals);

        void EndPiece()
        {
            lengths[state] = lengths.GetValueOrDefault(state) + length;
            state = FirstState;
            length = 0;
        }
    }

    /// <summary>The part of the larger content that is also in the other one, or 0 if it cannot reach the minimum.</summary>
    /// <returns>A number up to <see cref="MaxScore"/>.</returns>
    public static int Compare(ContentFingerprint left, ContentFingerprint right, int minimumScore)
    {
        long larger = Math.Max(left._contentLength, right._contentLength);
        long smaller = Math.Min(left._contentLength, right._contentLength);
        if (smaller == 0 || larger * (MaxScore - minimumScore) < (larger - smaller) * MaxScore)
        {
            return 0;
        }

        var common = 0L;
        var (x, y) = (left._hashes, right._hashes);
        for (int i = 0, j = 0; i < x.Length && j < y.Length;)
        {
            var order = x[i].CompareTo(y[j]);
            if (order == 0)
            {
                common += Math.Min(left._lengths[i], right._lengths[j]);
            }

            i += order <= 0 ? 1 : 0;
            j += order >= 0 ? 1 : 0;
        }

        return (int)(common * MaxScore / larger);
    }
}
