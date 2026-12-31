namespace GitEngineSharp.Files;

/// <summary>Resolves the symbolic links of a path.</summary>
internal static class RealPath
{
    private const int MaxLinks = 40;

    /// <summary>The limit of the system. Without it, the time to resolve a hostile path would grow with the square of its length.</summary>
    public static int MaxLength => OperatingSystem.IsWindows() ? 32767 : 4096;

    /// <summary>Gives the absolute path without any symbolic link. The parts that do not exist are kept.</summary>
    /// <param name="path">The path. As for the system, ".." applies after the links that precede it.</param>
    /// <param name="directory">The directory to which the path is relative. By default, the current one.</param>
    /// <exception cref="PathTooLongException">The path is too long, before or after following links.</exception>
    /// <exception cref="IOException">There are too many links, probably because they form a loop.</exception>
    public static string Resolve(string path, string? directory = null)
    {
        var full = Path.IsPathFullyQualified(path) ? path
            : OperatingSystem.IsWindows() ? Path.GetFullPath(path, directory ?? Directory.GetCurrentDirectory())
            : Path.Join(directory ?? Directory.GetCurrentDirectory(), path);
        ThrowIfTooLong(full);
        var result = Path.GetPathRoot(full)!;
        var links = 0;
        var remaining = new Stack<string>(Split(full[result.Length..]));
        while (remaining.TryPop(out var name))
        {
            if (name == "..")
            {
                result = Path.GetDirectoryName(result) ?? result;
                continue;
            }

            var current = Path.Join(result, name);
            ThrowIfTooLong(current);
            if (new FileInfo(current).LinkTarget is not { } target)
            {
                result = current;
                continue;
            }

            if (++links > MaxLinks)
            {
                throw new IOException($"The path '{path}' contains too many symbolic links.");
            }

            var root = Path.GetPathRoot(target)!;
            if (root.Length > 0)
            {
                result = Path.GetPathRoot(Path.GetFullPath(target))!;
            }

            foreach (var part in Split(target[root.Length..]))
            {
                remaining.Push(part);
            }
        }

        return result;
    }

    private static void ThrowIfTooLong(string path)
    {
        if (path.Length > MaxLength)
        {
            throw new PathTooLongException($"A path is longer than {MaxLength} characters.");
        }
    }

    /// <summary>Gives the names in the reverse order.</summary>
    private static IEnumerable<string> Split(string path) =>
        path.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries)
            .Where(name => name != ".")
            .Reverse();
}
