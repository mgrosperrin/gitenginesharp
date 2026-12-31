using GitEngineSharp.Files;

namespace GitEngineSharp.Ignoring;

/// <summary>Reads the files that contain rules: ".gitignore", "info/exclude" and the one of "core.excludesFile".</summary>
internal static class IgnoreFile
{
    /// <summary>Splits the content of a file into rules, in the order of the lines.</summary>
    /// <param name="content">The content. It must not change afterwards.</param>
    /// <param name="source">The name of the file in the rules.</param>
    /// <param name="ignoreCase">Whether the case of ASCII letters is ignored.</param>
    public static List<IgnoreRule> Parse(ReadOnlyMemory<byte> content, string source, bool ignoreCase)
    {
        var rules = new List<IgnoreRule>();
        if (content.Span.StartsWith("\uFEFF"u8))
        {
            content = content[3..];
        }

        for (var number = 1; !content.IsEmpty; number++)
        {
            var end = content.Span.IndexOf((byte)'\n');
            var line = end < 0 ? content : content[..end];
            content = end < 0 ? default : content[(end + 1)..];
            if (line.Span.StartsWith("#"u8))
            {
                continue;
            }

            if (line.Span.EndsWith("\r"u8))
            {
                line = line[..^1];
            }

            // For Git, a null character ends the line.
            var zero = line.Span.IndexOf((byte)0);
            line = TrimEnd(zero < 0 ? line : line[..zero]);
            if (!line.IsEmpty)
            {
                rules.Add(new IgnoreRule(source, number, line, ignoreCase));
            }
        }

        return rules;
    }

    /// <summary>Reads a ".gitignore" file of the working tree. Like Git, does not follow a symbolic link.</summary>
    /// <param name="path">The path of the file.</param>
    /// <param name="maxLength">The number of bytes that can be read.</param>
    /// <returns>The content. Empty if there is no ordinary file.</returns>
    /// <exception cref="GitInvalidDataException">The file is too large.</exception>
    /// <exception cref="IOException">The file cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The file cannot be read.</exception>
    public static byte[] ReadFromWorkTree(string path, int maxLength)
    {
        // A pipe, on which a program could wait forever, has a length of 0.
        var file = new FileInfo(path);
        return GetAttributes(path) is not null && file.Exists && file.LinkTarget is null && file.Length > 0 ? Read(path, maxLength) : [];
    }

    /// <summary>Reads a file that the user has designated, possibly through symbolic links.</summary>
    /// <param name="path">The path of the file, without symbolic links.</param>
    /// <param name="maxLength">The number of bytes that can be read.</param>
    /// <returns>The content. Empty if the file does not exist.</returns>
    /// <exception cref="GitInvalidDataException">The file is too large.</exception>
    /// <exception cref="IOException">This is not an ordinary file, or it cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The file cannot be read.</exception>
    public static byte[] ReadDesignated(string path, int maxLength)
    {
        const string NullDevice = "/dev/null";
        var file = new FileInfo(path);
        if (path == NullDevice || GetAttributes(path) is null)
        {
            return [];
        }

        if (!file.Exists || (file.Length == 0 && !FileOwner.IsOrdinaryFile(path)))
        {
            throw new IOException($"'{UntrustedText.Neutralize(path)}' is not an ordinary file: it cannot contain the names of the files to ignore.");
        }

        return Read(path, maxLength);
    }

    /// <summary>Gives null if there is no such file. Other methods also say so if access is denied: rules would be missed.</summary>
    private static FileAttributes? GetAttributes(string path)
    {
        try
        {
            return File.GetAttributes(path);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    private static byte[] Read(string path, int maxLength)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var content = new MemoryStream();
            var buffer = new byte[4096];
            int read;
            while ((read = file.Read(buffer)) > 0)
            {
                if (content.Length + read > maxLength)
                {
                    throw new GitInvalidDataException($"The file '{UntrustedText.Neutralize(path)}' and those of its parent directories contain too many rules.");
                }

                content.Write(buffer.AsSpan(0, read));
            }

            return content.ToArray();
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            // Deleted in the meantime.
            return [];
        }
    }

    /// <summary>Removes the spaces at the end, except one that follows a backslash.</summary>
    private static ReadOnlyMemory<byte> TrimEnd(ReadOnlyMemory<byte> line)
    {
        var text = line.Span;
        var length = text.TrimEnd((byte)' ').Length;
        if (length == text.Length)
        {
            return line;
        }

        // An even number of backslashes only designates backslashes.
        var backslashes = length - text[..length].TrimEnd((byte)'\\').Length;
        return int.IsOddInteger(backslashes) ? line[..(length + 1)] : line[..length];
    }
}
