using System.Diagnostics.CodeAnalysis;
using GitEngineSharp.Configuration;
using GitEngineSharp.Files;

namespace GitEngineSharp;

/// <summary>
/// The configuration of Git: the files of the computer, of the user and of the repository, with the files they include, and environment
/// variables. It is read once. The changes made by this object are visible at once, those of other programs after <see cref="Reload"/>.
/// </summary>
/// <remarks>This class can be used by several threads at the same time.</remarks>
public sealed class GitConfiguration
{
    private readonly ConfigurationSources _sources;
    private readonly Lock _reloadLock = new();
    private volatile Snapshot _snapshot;

    internal GitConfiguration(ConfigurationSources sources)
    {
        _sources = sources;
        Reload();
    }

    /// <summary>All the values, in the order in which they are read: the last one of a key takes precedence.</summary>
    public IReadOnlyList<GitConfigurationEntry> Entries => _snapshot.Entries;

    /// <summary>The files that the configuration comes from, and what the environment says about the other ones.</summary>
    internal ConfigurationSources Sources => _sources;

    /// <summary>The directory of the user for files such as "ignore", or null if it is unknown.</summary>
    internal string? UserDirectory => _sources.UserDirectory;

    /// <summary>Reads the configuration that applies outside any repository.</summary>
    /// <returns>The configuration.</returns>
    /// <exception cref="GitInvalidDataException">A file is invalid.</exception>
    /// <exception cref="IOException">A file cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">A file cannot be read.</exception>
    /// <remarks>
    /// Git chooses the place of the file of the computer when it is compiled. This library deduces it from the place of the "git" program,
    /// without launching it. The variable GIT_CONFIG_SYSTEM can give another place. The values of "git -c", that Git gives to the programs
    /// it launches, are not read. The condition "hostname" only sees the short name of the computer, except on Linux.
    /// </remarks>
    public static GitConfiguration Load() => new(ConfigurationSources.FromEnvironment(Environment.GetEnvironmentVariable));

    /// <summary>Reads all the files again.</summary>
    /// <exception cref="GitInvalidDataException">A file is invalid.</exception>
    /// <exception cref="IOException">A file cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">A file cannot be read.</exception>
    [MemberNotNull(nameof(_snapshot))]
    public void Reload()
    {
        // Otherwise, an older state could replace a more recent one.
        lock (_reloadLock)
        {
            _snapshot = new Snapshot(ConfigurationLoader.Load(_sources));
        }
    }

    /// <summary>Gives the value that takes precedence for a key.</summary>
    /// <param name="key">The key, such as "user.name" or "branch.main.remote".</param>
    /// <returns>The value, or null if there is none.</returns>
    /// <exception cref="ArgumentException">This is not a key.</exception>
    /// <exception cref="GitInvalidDataException">The key is present without a value.</exception>
    public string? GetString(string key) =>
        Find(key) is not { } entry ? null : entry.Value ?? throw CreateInvalidValue(entry, "a text");

    /// <summary>Gives all the values of a key.</summary>
    /// <param name="key">The key, such as "remote.origin.fetch".</param>
    /// <returns>The values, in the order in which they are read. Empty if there is none.</returns>
    /// <exception cref="ArgumentException">This is not a key.</exception>
    public IReadOnlyList<GitConfigurationEntry> GetAll(string key) =>
        _snapshot.ByKey.TryGetValue(ConfigurationKey.Parse(key).Canonical, out var entries) ? entries : [];

    /// <summary>Gives the value of a key as a Boolean. Like Git, accepts "yes", "on" and any number other than 0 as true.</summary>
    /// <param name="key">The key, such as "core.bare".</param>
    /// <returns>The value, or null if there is none.</returns>
    /// <exception cref="ArgumentException">This is not a key.</exception>
    /// <exception cref="GitInvalidDataException">The value is not a Boolean.</exception>
    public bool? GetBoolean(string key) =>
        Find(key) is not { } entry ? null : ConfigurationValue.ParseBoolean(entry.Value) ?? throw CreateInvalidValue(entry, "a Boolean");

    /// <summary>Gives the value of a key as an integer. Like Git, accepts the suffixes "k", "m" and "g".</summary>
    /// <param name="key">The key, such as "http.postBuffer".</param>
    /// <returns>The value, or null if there is none.</returns>
    /// <exception cref="ArgumentException">This is not a key.</exception>
    /// <exception cref="GitInvalidDataException">The value is not an integer.</exception>
    public long? GetInteger(string key) =>
        Find(key) is not { } entry ? null : ConfigurationValue.ParseInteger(entry.Value) ?? throw CreateInvalidValue(entry, "an integer");

    /// <summary>Gives the value of a key as a path. Like Git, replaces "~" and "~user" at the start by a home directory.</summary>
    /// <param name="key">The key, such as "core.excludesFile".</param>
    /// <returns>The value, or null if there is none.</returns>
    /// <exception cref="ArgumentException">This is not a key.</exception>
    /// <exception cref="GitInvalidDataException">The key is present without a value, or the home directory is unknown.</exception>
    public string? GetPath(string key) =>
        Find(key) is not { } entry
            ? null
            : (entry.Value is { } value ? ConfigurationValue.ExpandPath(value, _sources.Home) : null) ?? throw CreateInvalidValue(entry, "a path");

    /// <summary>Sets the only value of a key in a file. Other levels and included files are not changed: they can take precedence.</summary>
    /// <param name="key">The key.</param>
    /// <param name="value">The value.</param>
    /// <param name="level">The file to change. See <see cref="Add"/>.</param>
    /// <exception cref="ArgumentException">This is not a key, the value contains a null character, or the level cannot be changed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The file contains several values for this key. Remove them first if this is what you want.
    /// </exception>
    /// <exception cref="GitLockedException">Another program is changing the file.</exception>
    /// <exception cref="GitInvalidDataException">The file is invalid.</exception>
    /// <exception cref="IOException">The file cannot be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The file cannot be written.</exception>
    public void Set(string key, string value, GitConfigurationLevel level = GitConfigurationLevel.Local)
    {
        var parsed = ConfigurationKey.Parse(key);
        CheckValue(value);
        Change(level, (content, file) =>
        {
            var existing = file.Entries.FindAll(e => e.Key == parsed.Canonical);
            return existing.Count switch
            {
                0 => ConfigurationEditor.Add(content, file, parsed, value),
                1 => ConfigurationEditor.Replace(content, existing[0], parsed, value),
                _ => throw new InvalidOperationException($"'{ConfigurationKey.RemoveCredentials(key)}' has several values. Remove them first, or add another one."),
            };
        });
    }

    /// <summary>Adds a value to those that a key already has in a file.</summary>
    /// <param name="key">The key.</param>
    /// <param name="value">The value.</param>
    /// <param name="level">
    /// The file to change. For the worktree, this is the file of the repository if "extensions.worktreeConfig" is not enabled. The file is
    /// created if it does not exist.
    /// </param>
    /// <exception cref="ArgumentException">This is not a key, the value contains a null character, or the level cannot be changed.</exception>
    /// <exception cref="GitLockedException">Another program is changing the file.</exception>
    /// <exception cref="GitInvalidDataException">The file is invalid.</exception>
    /// <exception cref="IOException">The file cannot be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The file cannot be written.</exception>
    public void Add(string key, string value, GitConfigurationLevel level = GitConfigurationLevel.Local)
    {
        var parsed = ConfigurationKey.Parse(key);
        CheckValue(value);
        Change(level, (content, file) => ConfigurationEditor.Add(content, file, parsed, value));
    }

    /// <summary>Removes all the values of a key from a file.</summary>
    /// <param name="key">The key.</param>
    /// <param name="level">The file to change. See <see cref="Add"/>.</param>
    /// <returns>Whether the file contained the key.</returns>
    /// <exception cref="ArgumentException">This is not a key, or the level cannot be changed.</exception>
    /// <exception cref="GitLockedException">Another program is changing the file.</exception>
    /// <exception cref="GitInvalidDataException">The file is invalid.</exception>
    /// <exception cref="IOException">The file cannot be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The file cannot be written.</exception>
    public bool Remove(string key, GitConfigurationLevel level = GitConfigurationLevel.Local)
    {
        var parsed = ConfigurationKey.Parse(key);
        return Change(
            level, (content, file) => file.Entries.Exists(e => e.Key == parsed.Canonical) ? ConfigurationEditor.Remove(content, file, parsed.Canonical) : null);
    }

    private static void CheckValue(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArgumentException("A configuration value cannot contain a null character.", nameof(value));
        }
    }

    private static GitInvalidDataException CreateInvalidValue(GitConfigurationEntry entry, string expected) =>
        new($"The value of the configuration key {UntrustedText.Neutralize(entry.ToString())} is not {expected}.");

    private GitConfigurationEntry? Find(string key) => GetAll(key) is [.., var last] ? last : null;

    private bool Change(GitConfigurationLevel level, Func<byte[], ConfigurationFile, byte[]?> change)
    {
        var path = GetFile(level);
        if (level == GitConfigurationLevel.Global && Path.GetDirectoryName(path) is { Length: > 0 } directory)
        {
            Directory.CreateDirectory(directory);
        }

        using (var file = new LockFile(path))
        {
            var content = ConfigurationLoader.ReadFile(path) ?? [];
            if (change(content, ConfigurationFile.Parse(content, path)) is not { } changed)
            {
                return false;
            }

            file.Content.Write(changed);
            file.Commit();
        }

        Reload();
        return true;
    }

    private string GetFile(GitConfigurationLevel level) => level switch
    {
        GitConfigurationLevel.System => _sources.SystemFile,

        // The second file is used unless only the first one exists.
        GitConfigurationLevel.Global => _sources.GlobalFiles switch
        {
            [var first, var second] when !File.Exists(second) && File.Exists(first) => first,
            [.., var last] => last,
            _ => null,
        },
        GitConfigurationLevel.Local => _sources.LocalFile,
        GitConfigurationLevel.Worktree => ConfigurationLoader.HasWorktreeFile(_sources) ? _sources.WorktreeFile : _sources.LocalFile,
        _ => null,
    }
    ?? throw new ArgumentException($"There is no file to change for the level '{level}'.", nameof(level));

    private sealed class Snapshot(IReadOnlyList<GitConfigurationEntry> entries)
    {
        public IReadOnlyList<GitConfigurationEntry> Entries { get; } = entries;

        public Dictionary<string, List<GitConfigurationEntry>> ByKey { get; } =
            entries.GroupBy(e => e.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
    }
}
