namespace GitEngineSharp.Fetching;

/// <summary>
/// Finds the names that cannot exist together, since Git can store references in files: a name cannot also be a directory and, on some
/// systems, two names cannot only differ by the case of their letters.
/// </summary>
internal sealed class ReferenceNames
{
    /// <summary>The names and the directories, with the number of names in each directory.</summary>
    private readonly Dictionary<GitPath, int> _directories = [];
    private readonly HashSet<GitPath> _names = [];

    /// <summary>How each name or directory is really written, or null if the case matters.</summary>
    private readonly Dictionary<string, string>? _spellings;

    public ReferenceNames(IEnumerable<GitPath> names, bool ignoresCase)
    {
        _spellings = ignoresCase ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) : null;
        foreach (var name in names)
        {
            Add(name);
        }
    }

    public void Add(GitPath name)
    {
        _names.Add(name);
        _spellings?.TryAdd(name.ToString(), name.ToString());
        foreach (var directory in GetDirectories(name))
        {
            _directories[directory] = _directories.GetValueOrDefault(directory) + 1;
            _spellings?.TryAdd(directory.ToString(), directory.ToString());
        }
    }

    public void Remove(GitPath name)
    {
        _names.Remove(name);
        _spellings?.Remove(name.ToString());
        foreach (var directory in GetDirectories(name))
        {
            if (--_directories[directory] == 0)
            {
                _directories.Remove(directory);
                _spellings?.Remove(directory.ToString());
            }
        }
    }

    /// <summary>Says why a new name cannot be used, or returns null.</summary>
    public string? FindConflict(GitPath name)
    {
        if (_directories.ContainsKey(name) || GetDirectories(name).Any(_names.Contains))
        {
            return "The name conflicts with that of another reference.";
        }

        return _spellings is not null && GetDirectories(name).Prepend(name).Select(n => n.ToString())
            .Any(n => _spellings.TryGetValue(n, out var spelling) && spelling != n)
            ? "The name only differs from that of another reference by the case of the letters."
            : null;
    }

    /// <summary>"refs" and "refs/heads" for "refs/heads/main".</summary>
    private static IEnumerable<GitPath> GetDirectories(GitPath name)
    {
        for (var i = 0; i < name.Bytes.Length; i++)
        {
            if (name.Bytes[i] == '/')
            {
                yield return new GitPath(name.Bytes[..i].ToArray());
            }
        }
    }
}
