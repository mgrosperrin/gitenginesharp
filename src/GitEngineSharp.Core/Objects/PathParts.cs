namespace GitEngineSharp.Objects;

/// <summary>The names of the directories and of the file that make a path.</summary>
internal static class PathParts
{
    /// <summary>Splits a path given by the application. A final "/" is allowed, as in Git.</summary>
    /// <exception cref="ArgumentException">The path does not start from the root of the repository, or is not in its simplest form.</exception>
    public static GitPath[] Split(GitPath path)
    {
        var rest = path.Bytes is [.. var start, (byte)'/'] ? path.Memory[..start.Length] : path.Memory;
        var parts = new List<GitPath>();
        while (true)
        {
            var end = rest.Span.IndexOf((byte)'/');
            var part = end < 0 ? rest : rest[..end];
            if (part.IsEmpty || part.Span.SequenceEqual("."u8) || part.Span.SequenceEqual(".."u8))
            {
                throw new ArgumentException($"'{path}' is not a path from the root of the repository.", nameof(path));
            }

            parts.Add(new GitPath(part));
            if (end < 0)
            {
                return [.. parts];
            }

            rest = rest[(end + 1)..];
        }
    }
}
