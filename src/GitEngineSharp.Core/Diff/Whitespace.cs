namespace GitEngineSharp.Diff;

/// <summary>Rewrites lines so that those which differ only by an ignored whitespace become identical.</summary>
internal static class Whitespace
{
    private const GitWhitespaceOptions IgnoredInLines =
        GitWhitespaceOptions.IgnoreCarriageReturnAtEndOfLine
        | GitWhitespaceOptions.IgnoreAtEndOfLine
        | GitWhitespaceOptions.IgnoreAmount
        | GitWhitespaceOptions.IgnoreAll;

    public static LineSet Normalize(LineSet lines, GitWhitespaceOptions options, CancellationToken cancellationToken)
    {
        if ((options & IgnoredInLines) == 0)
        {
            return lines;
        }

        var content = GC.AllocateUninitializedArray<byte>(lines.ContentLength);
        var ends = new int[lines.Count];
        var length = 0;
        for (var i = 0; i < ends.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            length += Normalize(lines[i].Span, options, content.AsSpan(length));
            ends[i] = length;
        }

        return new LineSet(content.AsMemory(0, length), ends);
    }

    /// <summary>
    /// Whether all the lines of a range are blank. With an option that ignores whitespace in lines, those with only
    /// whitespace are too, even if the option itself concerns something else. This is what Git does.
    /// </summary>
    public static bool AreBlank(LineSet lines, int start, int count, GitWhitespaceOptions options)
    {
        for (var i = start; i < start + count; i++)
        {
            var line = lines[i].Span;
            if ((options & IgnoredInLines) == 0 ? line is not [(byte)'\n'] : line.ContainsAnyExcept(" \t\r\n"u8))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Whether a byte is whitespace for Git. Vertical tabs and form feeds are not.</summary>
    public static bool IsWhitespace(byte value) => value is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n';

    private static int Normalize(ReadOnlySpan<byte> line, GitWhitespaceOptions options, Span<byte> destination)
    {
        const GitWhitespaceOptions ignoredAtEnd =
            GitWhitespaceOptions.IgnoreAtEndOfLine | GitWhitespaceOptions.IgnoreAmount | GitWhitespaceOptions.IgnoreAll;

        if ((options & ignoredAtEnd) == 0)
        {
            line = line is [.., (byte)'\r', (byte)'\n'] ? line[..^2] : line is [.., (byte)'\n'] ? line[..^1] : line;
        }

        while ((options & ignoredAtEnd) != 0 && !line.IsEmpty && IsWhitespace(line[^1]))
        {
            line = line[..^1];
        }

        if ((options & (GitWhitespaceOptions.IgnoreAmount | GitWhitespaceOptions.IgnoreAll)) == 0)
        {
            line.CopyTo(destination);
            return line.Length;
        }

        var length = 0;
        var followsWhitespace = false;
        foreach (var value in line)
        {
            if (!IsWhitespace(value))
            {
                destination[length++] = value;
                followsWhitespace = false;
            }
            else if (!followsWhitespace)
            {
                followsWhitespace = true;
                if (!options.HasFlag(GitWhitespaceOptions.IgnoreAll))
                {
                    destination[length++] = (byte)' ';
                }
            }
        }

        return length;
    }
}
