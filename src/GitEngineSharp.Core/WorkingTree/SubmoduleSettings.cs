using System.Text;
using GitEngineSharp.Configuration;
using GitEngineSharp.Repositories;
using GitEngineSharp.Staging;

namespace GitEngineSharp.WorkingTree;

/// <summary>
/// Tells which changes of each submodule the settings hide. The configuration takes precedence over ".gitmodules", which takes precedence
/// over "diff.ignoreSubmodules". As in Git, the name of a submodule is only known if ".gitmodules" gives its path. Several threads can use it.
/// If ".gitmodules" is not an ordinary file, or is in conflict and cannot be read, it hides nothing: more changes are then shown, never less.
/// </summary>
/// <param name="repository">The repository, which must have a working tree.</param>
/// <param name="objects">Its objects.</param>
/// <param name="index">The index.</param>
/// <param name="files">The files of the working tree.</param>
/// <param name="readHeadTree">Reads the tree of the last commit, or gives null if there is none.</param>
internal sealed class SubmoduleSettings(
    DiskRepository repository, IObjectStore objects, StagingIndex index, WorkingTreeFiles files, Func<GitTree?> readHeadTree)
{
    private const string FileName = ".gitmodules";
    private const string SectionPrefix = "submodule.";

    // The file comes with the commits, and can thus be hostile.
    private const int MaxLength = 16 * 1024 * 1024;

    private readonly Lazy<Dictionary<GitPath, Submodule>> _submodules = new(() => Read(repository, objects, index, files, readHeadTree));

    /// <summary>Gives what is hidden for the submodule at a path.</summary>
    /// <exception cref="GitInvalidDataException">A setting or ".gitmodules" is invalid.</exception>
    /// <exception cref="IOException">".gitmodules" cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">".gitmodules" cannot be read.</exception>
    public IgnoredSubmoduleChanges Get(GitPath path) =>
        (_submodules.Value.TryGetValue(path, out var submodule) ? GetSetting($"{SectionPrefix}{submodule.Name}.ignore") ?? submodule.Ignored : null)
            ?? GetSetting("diff.ignoreSubmodules")
            ?? IgnoredSubmoduleChanges.None;

    /// <summary>Whether ".gitmodules" gives a submodule at a path.</summary>
    /// <inheritdoc cref="Get"/>
    public bool Contains(GitPath path) => _submodules.Value.ContainsKey(path);

    private static Dictionary<GitPath, Submodule> Read(
        DiskRepository repository, IObjectStore objects, StagingIndex index, WorkingTreeFiles files, Func<GitTree?> readHeadTree)
    {
        var byName = new Dictionary<string, Submodule>();
        var byPath = new Dictionary<GitPath, Submodule>();
        var content = ReadFile(files) ?? ReadObject(objects, index, readHeadTree) ?? [];
        foreach (var entry in Parse(content, Path.Join(repository.WorkTree, FileName), index))
        {
            if (entry.Section?.Name is not { } section
                || !section.StartsWith(SectionPrefix, StringComparison.Ordinal)
                || entry.Name is not ("path" or "ignore")
                || !IsValidName(section[SectionPrefix.Length..]))
            {
                continue;
            }

            var value = entry.Value ?? throw new GitInvalidDataException($"The file '{FileName}' contains a key '{entry.Name}' without a value.");
            if (!byName.TryGetValue(section, out var submodule))
            {
                byName.Add(section, submodule = new Submodule(section[SectionPrefix.Length..]));
            }

            if (entry.Name == "ignore")
            {
                // As in Git, an unknown value changes nothing here, while it is an error in the configuration.
                submodule.Ignored = Parse(Encoding.UTF8.GetString(value)) ?? submodule.Ignored;
            }
            else if (!value.AsSpan().StartsWith("-"u8))
            {
                // The last path of a submodule and the last submodule of a path are those that count.
                if (submodule.Path is { } previous && byPath.GetValueOrDefault(previous) == submodule)
                {
                    byPath.Remove(previous);
                }

                submodule.Path = new GitPath(value);
                byPath[submodule.Path.Value] = submodule;
            }
        }

        return byPath;
    }

    private static List<ConfigurationFile.Entry> Parse(byte[] content, string path, StagingIndex index)
    {
        try
        {
            return ConfigurationFile.Parse(content, path).Entries;
        }
        catch (GitInvalidDataException) when (index.Find(FileName, stage: 2) is not null || index.Find(FileName, stage: 3) is not null)
        {
            // It contains the markers of the conflict.
            return [];
        }
    }

    private static byte[]? ReadFile(WorkingTreeFiles files)
    {
        if (files.Read(FileName) is not { } state)
        {
            return null;
        }

        // Git documents that it does not accept a link, which could lead anywhere, although some versions follow it.
        var path = files.GetFullPath(FileName);
        return state.Mode is GitFileMode.File or GitFileMode.Executable && !(state.Stamp.Size == 0 && SpecialFile.IsSpecial(path))
            ? ConfigurationLoader.ReadFile(path, MaxLength)
            : [];
    }

    /// <summary>Reads what the index has or, failing that, the last commit.</summary>
    private static byte[]? ReadObject(IObjectStore objects, StagingIndex index, Func<GitTree?> readHeadTree)
    {
        var (mode, id) = index.Find(FileName) is { IsIntentToAdd: false } entry
            ? (entry.Mode, entry.Id)
            : readHeadTree()?.Entries.Where(e => e.Name == FileName).Select(e => (e.Mode, e.Id)).FirstOrDefault() ?? default;
        if (mode == GitFileMode.None)
        {
            return null;
        }

        if (mode is not (GitFileMode.File or GitFileMode.Executable))
        {
            return [];
        }

        var value = objects.Read(id, CancellationToken.None) ?? throw new GitObjectNotFoundException(id);
        return value.Type != GitObjectType.Blob ? throw new GitInvalidDataException($"The object of '{FileName}' is not a file.")
            : value.Content.Length > MaxLength ? throw new GitInvalidDataException($"The file '{FileName}' is too large.")
            : value.Content.ToArray();
    }

    /// <summary>Whether a name is accepted. As in Git, one that could designate another directory is left out.</summary>
    private static bool IsValidName(string name) =>
        name.Length > 0 && !name.Contains('\0', StringComparison.Ordinal) && !name.Split('/', '\\').Contains("..");

    private static IgnoredSubmoduleChanges? Parse(string value) => value switch
    {
        "none" => IgnoredSubmoduleChanges.None,
        "untracked" => IgnoredSubmoduleChanges.Untracked,
        "dirty" => IgnoredSubmoduleChanges.Dirty,
        "all" => IgnoredSubmoduleChanges.All,
        _ => null,
    };

    private IgnoredSubmoduleChanges? GetSetting(string key) =>
        repository.Configuration.GetString(key) is not { } value ? null
            : Parse(value) ?? throw new GitInvalidDataException(
                $"The value of the configuration key '{UntrustedText.Neutralize(key)}' is not 'none', 'untracked', 'dirty' or 'all'.");

    private sealed class Submodule(string name)
    {
        public string Name => name;

        public GitPath? Path { get; set; }

        public IgnoredSubmoduleChanges? Ignored { get; set; }
    }
}
