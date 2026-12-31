using System.Text;
using GitEngineSharp.Files;

namespace GitEngineSharp.Configuration;

/// <summary>Reads all the levels of the configuration, with the files they include.</summary>
internal sealed class ConfigurationLoader
{
    /// <summary>The limit of Git.</summary>
    private const int MaxDepth = 10;

    // Files that include each other several times could otherwise be read billions of times.
    private const int MaxFiles = 10_000;
    private const int MaxTotalLength = 64 * 1024 * 1024;

    private readonly ConfigurationSources _sources;
    private readonly List<GitConfigurationEntry> _entries = [];
    private readonly bool _isLookingForUrls;
    private int _fileCount;
    private int _totalLength;
    private bool _isUrlForbidden;
    private IReadOnlyList<string>? _remoteUrls;

    private ConfigurationLoader(ConfigurationSources sources, bool isLookingForUrls)
    {
        _sources = sources;
        _isLookingForUrls = isLookingForUrls;
    }

    /// <summary>Reads the configuration.</summary>
    /// <returns>All the values, in order: the last one of a key takes precedence.</returns>
    /// <exception cref="GitInvalidDataException">A file is invalid, or files include each other without end.</exception>
    /// <exception cref="IOException">A file cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">A file cannot be read.</exception>
    public static IReadOnlyList<GitConfigurationEntry> Load(ConfigurationSources sources)
    {
        var loader = new ConfigurationLoader(sources, isLookingForUrls: false);
        loader.LoadAll();
        return loader._entries;
    }

    /// <summary>Whether the current worktree has a file of its own. Included files do not count, as in Git.</summary>
    public static bool HasWorktreeFile(ConfigurationSources sources)
    {
        const string Key = "extensions.worktreeconfig";
        return sources.LocalFile is { } path
            && ReadFile(path, MaxTotalLength) is { } content
            && ConfigurationFile.Parse(content, path).Entries.LastOrDefault(e => e.Key == Key) is { } entry
            && (ConfigurationValue.ParseBoolean(GetText(entry.Value))
                ?? throw new GitInvalidDataException($"The value of '{Key}' is not a Boolean in '{UntrustedText.Neutralize(path)}'."));
    }

    /// <summary>Reads a file, or returns null if it does not exist.</summary>
    public static byte[]? ReadFile(string path, int maxLength = MaxTotalLength)
    {
        if (path.Length == 0)
        {
            return null;
        }

        try
        {
            // The size is not known in advance if the path designates a device.
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var content = new MemoryStream();
            var buffer = new byte[4096];
            int read;
            while ((read = file.Read(buffer)) > 0)
            {
                if (content.Length + read > maxLength)
                {
                    throw new GitInvalidDataException($"The configuration file '{UntrustedText.Neutralize(path)}' is too large.");
                }

                content.Write(buffer.AsSpan(0, read));
            }

            return content.ToArray();
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    private static string? GetText(byte[]? value) => value is null ? null : Encoding.UTF8.GetString(value);

    private static bool IsRemoteUrl(string key) =>
        key.StartsWith("remote.", StringComparison.Ordinal) && key.EndsWith(".url", StringComparison.Ordinal) && key.Length > "remote.url".Length;

    private void LoadAll()
    {
        if (_sources.SystemFile is { } system)
        {
            Load(system, GitConfigurationLevel.System, depth: 0);
        }

        foreach (var path in _sources.GlobalFiles)
        {
            try
            {
                Load(path, GitConfigurationLevel.Global, depth: 0);
            }
            catch (UnauthorizedAccessException) when (!CanRead(path))
            {
                // Git also ignores the file of the user if it cannot read it, for instance when a service runs with the home of someone else.
            }
        }

        if (_sources.LocalFile is { } local)
        {
            Load(local, GitConfigurationLevel.Local, depth: 0);
        }

        if (HasWorktreeFile(_sources))
        {
            Load(_sources.WorktreeFile!, GitConfigurationLevel.Worktree, depth: 0);
        }

        foreach (var (name, value) in _sources.EnvironmentValues)
        {
            string key;
            try
            {
                key = ConfigurationKey.Parse(name).Canonical;
            }
            catch (ArgumentException e)
            {
                throw new GitInvalidDataException("An environment variable GIT_CONFIG_KEY_n does not contain a valid key.", e);
            }

            Add(new GitConfigurationEntry(key, value, GitConfigurationLevel.Environment, null), depth: 0);
        }
    }

    private static bool CanRead(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void Load(string path, GitConfigurationLevel level, int depth)
    {
        if (ReadFile(path, MaxTotalLength - _totalLength) is not { } content)
        {
            return;
        }

        if (depth > MaxDepth || ++_fileCount > MaxFiles)
        {
            throw new GitInvalidDataException(
                $"Too many configuration files are included, the last one being '{UntrustedText.Neutralize(path)}'. They may include each other.");
        }

        _totalLength += content.Length;
        foreach (var entry in ConfigurationFile.Parse(content, path).Entries)
        {
            // A long name of section can be repeated in many keys.
            var key = entry.Key;
            _totalLength += key.Length;
            if (_totalLength > MaxTotalLength)
            {
                throw new GitInvalidDataException($"The configuration file '{UntrustedText.Neutralize(path)}' is too large.");
            }

            Add(new GitConfigurationEntry(key, GetText(entry.Value), level, path), depth);
        }
    }

    private void Add(GitConfigurationEntry entry, int depth)
    {
        if (_isUrlForbidden && IsRemoteUrl(entry.Key))
        {
            throw new GitInvalidDataException(
                $"'{UntrustedText.Neutralize(entry.FilePath!)}' cannot contain the URL of a remote: it is included by an \"includeIf\" section, and another one depends on these URLs.");
        }

        _entries.Add(entry);
        const string Prefix = "includeif.";
        const string Suffix = ".path";
        if (entry.Key == "include.path")
        {
            Include(entry, depth);
        }
        else if (entry.Key.StartsWith(Prefix, StringComparison.Ordinal)
            && entry.Key.EndsWith(Suffix, StringComparison.Ordinal)
            && entry.Key.Length > Prefix.Length + Suffix.Length
            && IsMet(entry.Key[Prefix.Length..^Suffix.Length], entry.FilePath))
        {
            var wasForbidden = _isUrlForbidden;
            _isUrlForbidden |= _isLookingForUrls;
            Include(entry, depth);
            _isUrlForbidden = wasForbidden;
        }
    }

    private void Include(GitConfigurationEntry entry, int depth)
    {
        var path = entry.Value is null ? null : ConfigurationValue.ExpandPath(entry.Value, _sources.Home);
        if (path is null || (entry.FilePath is null && !Path.IsPathRooted(path)))
        {
            throw new GitInvalidDataException(
                $"The value of 'include.path' in {(entry.FilePath is { } file ? $"'{UntrustedText.Neutralize(file)}'" : "an environment variable")} does not designate a file.");
        }

        if (path.Contains('\0', StringComparison.Ordinal) || path.Length == 0)
        {
            return;
        }

        Load(Path.IsPathRooted(path) ? path : Path.Join(Path.GetDirectoryName(entry.FilePath), path), entry.Level, depth + 1);
    }

    /// <summary>Evaluates a condition. An unknown one is not met, as in Git.</summary>
    private bool IsMet(string condition, string? file)
    {
        var colon = condition.IndexOf(':', StringComparison.Ordinal);
        const string RemoteUrl = "hasconfig:remote.*.url:";
        if (condition.StartsWith(RemoteUrl, StringComparison.Ordinal))
        {
            return _isLookingForUrls || GetRemoteUrls().Any(url => IsMatch(condition[RemoteUrl.Length..], url, isPath: true));
        }

        var pattern = condition[(colon + 1)..];
        return (colon < 0 ? "" : condition[..colon]) switch
        {
            "gitdir" => IsInside(_sources.GitDirectory, pattern, file, ignoreCase: false),
            "gitdir/i" => IsInside(_sources.GitDirectory, pattern, file, ignoreCase: true),
            "worktree" => IsInside(_sources.WorkTree, pattern, file, ignoreCase: false),
            "worktree/i" => IsInside(_sources.WorkTree, pattern, file, ignoreCase: true),
            "onbranch" => _sources.GetBranch() is { } branch && IsMatch(pattern.EndsWith('/') ? pattern + "**" : pattern, branch, isPath: true),
            "hostname" => IsMatch(pattern, _sources.GetHostName(), isPath: false),
            _ => false,
        };
    }

    private static bool IsMatch(string pattern, string text, bool isPath, bool ignoreCase = false) =>
        new WildcardPattern(Encoding.UTF8.GetBytes(pattern), isPath, ignoreCase).IsMatch(Encoding.UTF8.GetBytes(text));

    private static string WithSlashes(string path) => OperatingSystem.IsWindows() ? path.Replace('\\', '/') : path;

    private bool IsInside(string? directory, string pattern, string? file, bool ignoreCase)
    {
        if (directory is null)
        {
            return false;
        }

        pattern = ConfigurationValue.ExpandPath(pattern, _sources.Home) ?? pattern;
        var prefix = "";
        if (pattern.StartsWith("./", StringComparison.Ordinal))
        {
            if (file is null)
            {
                throw new GitInvalidDataException("A condition of \"includeIf\" that starts with \"./\" must come from a file.");
            }

            // The directory of the file is not a pattern: its special characters have no meaning.
            prefix = WithSlashes(Path.GetDirectoryName(RealPath.Resolve(file))!).TrimEnd('/') + "/";
            pattern = pattern[2..];
        }
        else if (!Path.IsPathRooted(pattern))
        {
            pattern = "**/" + pattern;
        }

        if (pattern.EndsWith('/') || (pattern.Length == 0 && prefix.Length > 0))
        {
            pattern += "**";
        }

        var comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var given = directory == _sources.GitDirectory ? _sources.GivenGitDirectory : null;
        return new[] { RealPath.Resolve(directory), Path.GetFullPath(given ?? directory) }
            .Select(path => WithSlashes(Path.TrimEndingDirectorySeparator(path)))
            .Any(path => path.StartsWith(prefix, comparison) && IsMatch(pattern, path[prefix.Length..], isPath: true, ignoreCase));
    }

    /// <summary>Finds the URLs of the remotes in all the files, before the values that depend on them.</summary>
    private IReadOnlyList<string> GetRemoteUrls()
    {
        if (_remoteUrls is null)
        {
            var loader = new ConfigurationLoader(_sources, isLookingForUrls: true);
            loader.LoadAll();
            _remoteUrls = [.. loader._entries.Where(e => IsRemoteUrl(e.Key)).Select(e => e.Value).OfType<string>()];
        }

        return _remoteUrls;
    }
}
