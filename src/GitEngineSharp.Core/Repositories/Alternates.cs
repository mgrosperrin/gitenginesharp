using System.Text;
using GitEngineSharp.Configuration;
using GitEngineSharp.Files;

namespace GitEngineSharp.Repositories;

/// <summary>Finds the "objects" directories of other repositories, from which a repository borrows objects.</summary>
internal static class Alternates
{
    /// <summary>As in Git, a repository can borrow from one that borrows itself, and so on.</summary>
    private const int MaxDepth = 5;

    private const int MaxFileLength = 1024 * 1024;

    /// <summary>Lists the directories, from the closest one. Those that do not exist are ignored, like Git: their objects will be missing.</summary>
    /// <param name="directory">The "objects" directory of the repository.</param>
    public static IReadOnlyList<string> Find(string directory)
    {
        var known = new HashSet<string> { RealPath.Resolve(directory) };
        var found = new List<string>();
        var current = known.ToList();
        for (var depth = 0; depth <= MaxDepth && current.Count > 0; depth++)
        {
            current = [.. current.SelectMany(Read).Where(d => Directory.Exists(d) && known.Add(d))];
            found.AddRange(current);
        }

        return found;
    }

    private static IEnumerable<string> Read(string directory)
    {
        var path = Path.Join(directory, "info", "alternates");
        if (Resolve(path, directory) is not { } file || !FileOwner.IsOrdinaryFile(file) || ConfigurationLoader.ReadFile(path, MaxFileLength) is not { } content)
        {
            yield break;
        }

        foreach (var line in Encoding.UTF8.GetString(content).Split('\n'))
        {
            // Quotes allow special characters. If they are malformed, they are a part of the path.
            var target = line.StartsWith('"') ? QuotedText.Read(line) ?? line : line;
            if (target.Length > 0 && target[0] != '#' && !target.Contains('\0', StringComparison.Ordinal) && Resolve(target, directory) is { } found)
            {
                yield return found;
            }
        }
    }

    /// <summary>Gives a real path, or null if this is impossible: the path is too long, or its links form a loop.</summary>
    private static string? Resolve(string path, string directory)
    {
        try
        {
            return RealPath.Resolve(path, directory);
        }
        catch (IOException)
        {
            return null;
        }
    }
}
