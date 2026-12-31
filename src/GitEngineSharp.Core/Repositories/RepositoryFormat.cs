using System.Text;
using GitEngineSharp.Configuration;

namespace GitEngineSharp.Repositories;

/// <summary>What the configuration says about the files of the repository, which must be known before anything else is read.</summary>
internal sealed record RepositoryFormat
{
    private const string UpgradeAdvice = "This version of the library cannot use this repository.";

    public GitHashAlgorithm HashAlgorithm { get; private init; } = GitHashAlgorithm.Sha1;

    /// <summary>Whether references are stored in the "reftable" format.</summary>
    public bool HasReftable { get; private init; }

    /// <summary>The remote that has the missing objects of a partial clone, or null if this is not one.</summary>
    public string? PartialCloneRemote { get; private init; }

    /// <summary>"core.bare", or null if it is not set.</summary>
    public bool? IsBare { get; private init; }

    /// <summary>"core.worktree", or null if it is not set.</summary>
    public string? WorkTree { get; private init; }

    /// <exception cref="GitFeatureNotSupportedException">The references are stored in the "reftable" format.</exception>
    public static void ThrowIfReftable(RepositoryLocation location, RepositoryFormat format)
    {
        if (format.HasReftable)
        {
            throw new GitFeatureNotSupportedException(
                GitFeature.RepositoryFormat, $"the extension 'refstorage' in '{Path.Join(location.CommonDirectory, "config")}'", UpgradeAdvice);
        }
    }

    /// <summary>Reads the format. Like Git, only uses the files of the repository, without what they include.</summary>
    /// <exception cref="GitInvalidDataException">The configuration is invalid.</exception>
    /// <exception cref="GitFeatureNotSupportedException">The format or an extension is not supported.</exception>
    public static RepositoryFormat Read(RepositoryLocation location)
    {
        var path = Path.Join(location.CommonDirectory, "config");
        var entries = ReadEntries(path);
        var format = new RepositoryFormat();
        var version = GetLast("core.repositoryformatversion") is { } text
            ? ConfigurationValue.ParseInteger(text) ?? throw CreateInvalidValue("core.repositoryFormatVersion")
            : -1;
        if (version > 1)
        {
            throw new GitFeatureNotSupportedException(GitFeature.RepositoryFormat, $"version {version} in '{path}'", UpgradeAdvice);
        }

        // Git ignores the extensions if there is no version.
        var hasWorktreeFile = false;
        foreach (var (key, value) in version < 0 ? [] : entries.Where(e => e.Key.StartsWith("extensions.", StringComparison.Ordinal)))
        {
            var name = key["extensions.".Length..];
            switch (name)
            {
                case "noop" or "preciousobjects":
                    // Nothing in this library deletes objects.
                    continue;
                case "worktreeconfig":
                    hasWorktreeFile = ConfigurationValue.ParseBoolean(value) ?? throw CreateInvalidValue(key);
                    continue;
                case "partialclone":
                    format = format with { PartialCloneRemote = value ?? throw CreateInvalidValue(key) };
                    continue;
                case "noop-v1" or "relativeworktrees":
                    break;
                case "objectformat":
                    format = format with
                    {
                        HashAlgorithm = value switch
                        {
                            "sha1" => GitHashAlgorithm.Sha1,
                            "sha256" => GitHashAlgorithm.Sha256,
                            _ => throw CreateUnsupportedExtension(name),
                        },
                    };
                    break;
                case "refstorage":
                    format = format with
                    {
                        HasReftable = value switch
                        {
                            "files" => false,
                            "reftable" => true,
                            _ => throw CreateUnsupportedExtension(name),
                        },
                    };
                    break;
                case "objectstorage" when value == "files":
                    break;
                case "submodulepathconfig" or "compatobjectformat" or "objectstorage":
                    throw CreateUnsupportedExtension(name);
                default:
                    if (version > 0)
                    {
                        throw CreateUnsupportedExtension(name);
                    }

                    continue;
            }

            if (version == 0)
            {
                throw new GitInvalidDataException(
                    $"'{path}' contains the extension '{name}', which requires 'core.repositoryFormatVersion' to be 1.");
            }
        }

        // The settings of the main working tree do not concern the other ones.
        if (!location.IsLinkedWorktree)
        {
            format = format.WithWorkTree(entries);
        }

        return hasWorktreeFile ? format.WithWorkTree(ReadEntries(Path.Join(location.GitDirectory, "config.worktree"))) : format;

        string? GetLast(string key) => entries.LastOrDefault(e => e.Key == key).Value;

        GitFeatureNotSupportedException CreateUnsupportedExtension(string name) =>
            new(GitFeature.RepositoryFormat, $"the extension '{UntrustedText.Neutralize(name)}' in '{path}'", UpgradeAdvice);
    }

    private static GitInvalidDataException CreateInvalidValue(string key) => new($"The value of '{key}' is invalid in the repository.");

    private static List<(string Key, string? Value)> ReadEntries(string path) => ConfigurationLoader.ReadFile(path) is { } content
        ? [.. ConfigurationFile.Parse(content, path).Entries.Select(e => (e.Key, e.Value is null ? null : Encoding.UTF8.GetString(e.Value)))]
        : [];

    private RepositoryFormat WithWorkTree(List<(string Key, string? Value)> entries)
    {
        var format = this;
        foreach (var (key, value) in entries)
        {
            format = key switch
            {
                "core.bare" => format with { IsBare = ConfigurationValue.ParseBoolean(value) ?? throw CreateInvalidValue(key) },
                "core.worktree" => format with { WorkTree = value ?? throw CreateInvalidValue(key) },
                _ => format,
            };
        }

        return format;
    }
}
