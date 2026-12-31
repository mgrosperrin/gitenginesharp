namespace GitEngineSharp.Conversion;

/// <summary>Converts the line endings of a file.</summary>
/// <param name="isAutomatic">Whether a content that does not look like a text is left as it is.</param>
/// <param name="usesCrlf">Whether the working tree has CRLF.</param>
internal sealed class LineEndings(bool isAutomatic, bool usesCrlf)
{
    /// <summary>Whether a checkout can change contents.</summary>
    public bool UsesCrlf => usesCrlf;

    /// <summary>Whether the content that has these statistics is stored as it is, whatever the index has.</summary>
    public bool IsKeptByAdd(TextStatistics content) => content.CrlfCount == 0 || (isAutomatic && content.IsBinary);

    /// <summary>Replaces CRLF by LF.</summary>
    /// <param name="content">The content of the working tree.</param>
    /// <param name="readIndexed">
    /// Gives the content that the index has for the file, or null if there is none. If it already has CRLF, the automatic mode keeps them.
    /// </param>
    /// <param name="irreversible">Called with a text if a checkout would not give the same line endings.</param>
    public ReadOnlyMemory<byte> ToRepository(
        ReadOnlyMemory<byte> content, Func<ReadOnlyMemory<byte>?>? readIndexed, Action<string>? irreversible)
    {
        var before = TextStatistics.Measure(content.Span);
        if (isAutomatic && before.IsBinary)
        {
            return content;
        }

        var isConverted = before.CrlfCount > 0 && !(isAutomatic && HasCrlf(readIndexed?.Invoke()));
        if (irreversible is not null)
        {
            CheckReversible(before, isConverted, irreversible);
        }

        return isConverted ? RemoveCarriageReturns(content.Span, content.Length - (int)before.CrlfCount) : content;
    }

    /// <summary>Replaces LF by CRLF, if the working tree uses them.</summary>
    /// <exception cref="GitException">The result would be too large.</exception>
    public ReadOnlyMemory<byte> ToWorkingTree(ReadOnlyMemory<byte> content)
    {
        if (!usesCrlf)
        {
            return content;
        }

        var statistics = TextStatistics.Measure(content.Span);
        return IsChangedByCheckout(statistics) ? AddCarriageReturns(content.Span, (int)statistics.LfCount) : content;
    }

    private static bool HasCrlf(ReadOnlyMemory<byte>? content) =>
        content is { } known && TextStatistics.Measure(known.Span) is { CrlfCount: > 0, IsBinary: false };

    /// <summary>In automatic mode, a content with mixed line endings is left as it is.</summary>
    private bool IsChangedByCheckout(TextStatistics content) =>
        usesCrlf && content.LfCount > 0 && !(isAutomatic && (content.IsBinary || content.CrlfCount > 0));

    private void CheckReversible(TextStatistics before, bool isConverted, Action<string> irreversible)
    {
        var stored = isConverted ? before with { CrlfCount = 0, LfCount = before.LfCount + before.CrlfCount } : before;
        var after = IsChangedByCheckout(stored) ? stored with { CrlfCount = stored.CrlfCount + stored.LfCount, LfCount = 0 } : stored;
        if (before.CrlfCount > 0 && after.CrlfCount == 0)
        {
            irreversible("CRLF would be replaced by LF");
        }
        else if (before.LfCount > 0 && after.LfCount == 0)
        {
            irreversible("LF would be replaced by CRLF");
        }
    }

    private static byte[] RemoveCarriageReturns(ReadOnlySpan<byte> content, int length)
    {
        var result = new byte[length];
        var written = 0;
        while (content.IndexOf("\r\n"u8) is >= 0 and var end)
        {
            content[..end].CopyTo(result.AsSpan(written));
            written += end;
            result[written++] = (byte)'\n';
            content = content[(end + 2)..];
        }

        content.CopyTo(result.AsSpan(written));
        return result;
    }

    private static byte[] AddCarriageReturns(ReadOnlySpan<byte> content, int count)
    {
        if (count > Array.MaxLength - content.Length)
        {
            throw new GitException("The content is too large to convert its line endings.");
        }

        var result = new byte[content.Length + count];
        var written = 0;
        var previous = (byte)0;
        foreach (var value in content)
        {
            if (value == '\n' && previous != '\r')
            {
                result[written++] = (byte)'\r';
            }

            result[written++] = previous = value;
        }

        return result;
    }
}
