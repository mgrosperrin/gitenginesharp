using System.Buffers;

namespace GitEngineSharp.Replaying;

/// <summary>Recognizes the "Name: value" lines at the end of a message, by the rules of "git interpret-trailers".</summary>
internal static class MessageFooter
{
    private const string Comment = "#";

    private static readonly string[] WrittenByGit = ["Signed-off-by: ", "(cherry picked from commit "];

    private static readonly SearchValues<char> NameCharacters =
        SearchValues.Create("-0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz");

    /// <summary>
    /// Whether the last paragraph, which cannot be the title, has only such lines. If Git wrote one of them, a quarter of the lines is enough.
    /// </summary>
    public static bool Exists(string message)
    {
        var lines = message.Split('\n');
        var title = Array.FindIndex(lines, IsEmpty);
        var end = FindEnd(lines);
        var start = end;
        while (start > 0 && !IsEmpty(lines[start - 1]))
        {
            start--;
        }

        if (title < 0 || start <= title)
        {
            return false;
        }

        var (known, others, isByGit, continues) = (0, 0, false, false);
        foreach (var line in lines.AsSpan(start, end - start))
        {
            if (line.StartsWith(Comment, StringComparison.Ordinal))
            {
                continues = false;
                continue;
            }

            if (line[0] is ' ' or '\t' or '\r')
            {
                others += continues ? 0 : 1;
                continue;
            }

            var isWritten = Array.Exists(WrittenByGit, p => line.StartsWith(p, StringComparison.Ordinal));
            isByGit |= isWritten;
            continues = isWritten || HasName(line);
            known += continues ? 1 : 0;
            others += continues ? 0 : 1;
        }

        return known > 0 && (others == 0 || (isByGit && known * 3 >= others));
    }

    /// <summary>Leaves out what follows the message: empty lines, comments, and the list of conflicts that old versions of Git added.</summary>
    private static int FindEnd(string[] lines)
    {
        var end = 0;
        var isConflictList = false;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            isConflictList = line == "Conflicts:" || (isConflictList && (IsEmpty(line) || line[0] is '\t' or '#'));
            if (!isConflictList && !IsEmpty(line) && !line.StartsWith(Comment, StringComparison.Ordinal))
            {
                end = i + 1;
            }
        }

        return end;
    }

    /// <summary>Whether a line starts with letters, digits or hyphens, then possibly spaces, then ":". A URL does not count.</summary>
    private static bool HasName(string line)
    {
        var length = line.AsSpan().IndexOfAnyExcept(NameCharacters);
        if (length <= 0)
        {
            return false;
        }

        var rest = line.AsSpan(length);
        return rest.TrimStart(" \t").StartsWith(":", StringComparison.Ordinal) && !rest.StartsWith("://", StringComparison.Ordinal);
    }

    private static bool IsEmpty(string line) => !line.AsSpan().ContainsAnyExcept(" \t\r");
}
