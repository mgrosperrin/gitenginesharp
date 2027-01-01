using System.Text;
using GitEngineSharp.Core.Tests.Staging;
using GitEngineSharp.Packs;
using GitEngineSharp.References;
using GitEngineSharp.Repositories;
using GitEngineSharp.Staging;
using GitEngineSharp.Tests;
using GitEngineSharp.WorkingTree;

namespace GitEngineSharp.Core.Tests.WorkingTree;

/// <summary>Reads the status of a test repository, and compares it with "git status".</summary>
internal static class StatusSample
{
    public static readonly GitStatusOptions ReadOnly = new() { UpdatesIndex = false };

    /// <summary>Creates a repository in which Git does not read the ignored files and the attributes of the user.</summary>
    public static TestRepository Create(GitHashAlgorithm algorithm = GitHashAlgorithm.Sha1)
    {
        var git = new TestRepository(algorithm);
        git.Environment["HOME"] = Path.Join(git.Root, "home");
        git.Environment["XDG_CONFIG_HOME"] = "";
        return git;
    }

    public static DiskRepository Open(this TestRepository git, GitRepositoryOptions? options = null)
    {
        var environment = RepositoryEnvironment.Read(
            name => name switch { "GIT_CONFIG_NOSYSTEM" or "GIT_ATTR_NOSYSTEM" => "1", "GIT_CONFIG_GLOBAL" => Path.Join(git.Root, "empty.config"), _ => null });
        return DiskRepository.Open(git.Path, options ?? new GitRepositoryOptions(), environment with { IsOwned = _ => true });
    }

    /// <summary>Opens the repository with the identities that <see cref="TestRepository"/> gives to Git.</summary>
    public static GitRepository OpenRepository(this TestRepository git, GitRepositoryOptions? options = null)
    {
        var environment = RepositoryEnvironment.Read(name => git.Environment.GetValueOrDefault(name) ?? name switch
        {
            "GIT_CONFIG_NOSYSTEM" or "GIT_ATTR_NOSYSTEM" => "1",
            "GIT_CONFIG_GLOBAL" => Path.Join(git.Root, "empty.config"),
            "GIT_AUTHOR_NAME" => "Author",
            "GIT_AUTHOR_EMAIL" => "author@example.com",
            "GIT_COMMITTER_NAME" => "Committer",
            "GIT_COMMITTER_EMAIL" => "committer@example.com",
            "GIT_AUTHOR_DATE" or "GIT_COMMITTER_DATE" => TestRepository.Date,
            _ => null,
        });
        return GitRepository.Open(git.Path, options, environment with { IsOwned = _ => true });
    }

    public static DiskObjectStore OpenObjectStore(this DiskRepository repository) => new(
        repository.Location.CommonDirectory, repository.Format.HashAlgorithm, DiskObjectOptions.Read(repository.Configuration), PackLimits.Default);

    public static GitStatus GetStatus(this TestRepository git, GitStatusOptions? options = null, GitRepositoryOptions? repositoryOptions = null)
    {
        var repository = git.Open(repositoryOptions);
        using var objects = repository.OpenObjectStore();
        return new StatusReader(repository, objects, new DiskReferenceStore(repository)).Read(options ?? ReadOnly, IndexSample.Token);
    }

    /// <summary>Checks that both programs find the same thing, and returns it.</summary>
    public static GitStatus CheckStatus(this TestRepository git, GitStatusOptions? options = null)
    {
        options ??= ReadOnly;
        var status = git.GetStatus(options);
        var untracked = options.UntrackedFiles is { } mode ? [$"--untracked-files={(mode == GitUntrackedFilesMode.None ? "no" : Lower(mode))}"] : Array.Empty<string>();
        string[] ignored = options.IgnoredFiles == GitIgnoredFilesMode.None ? [] : [$"--ignored={Lower(options.IgnoredFiles)}"];
        string[] arguments =
            ["--no-optional-locks", "status", "--porcelain=v2", "--branch", "-z", "--no-renames", .. untracked, .. ignored];
        var actual = git.Format(status).Order(StringComparer.Ordinal).ToList();
        var expected = RunGit();
        if (!expected.SequenceEqual(actual))
        {
            // If the size of a file changed, old versions of Git do not look whether a conversion explains it. Git does not see
            // either that new attributes change the meaning of a file whose dates are the same. This library sees it if the file was changed
            // in the same second as the index, which Git can tell apart when it uses nanoseconds. It must not see more for other files.
            git.Environment["GIT_INDEX_FILE"] = git.WriteIndexWithoutStamps(onlyRecent: expected.Count < actual.Count);
            expected = RunGit();
            git.Environment.Remove("GIT_INDEX_FILE");
        }

        Assert.Equal(expected, actual);
        return status;

        List<string> RunGit() =>
            [.. Encoding.Latin1.GetString(git.Run([], arguments)).Split('\0', StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal)];

        static string Lower<T>(T value) => value!.ToString()!.ToLowerInvariant();
    }

    /// <summary>Writes a copy of the index in which nothing is known about the files, so that Git compares their content.</summary>
    /// <param name="git">The repository.</param>
    /// <param name="onlyRecent">Whether to keep what is known about the files that are older than the index.</param>
    public static string WriteIndexWithoutStamps(this TestRepository git, bool onlyRecent = false)
    {
        var index = git.OpenIndex(git.Open().Format.HashAlgorithm).Read(IndexSample.Token);
        var path = Path.Join(git.Root, "without-stamps.index");
        var copy = new StagingIndex(index.Algorithm, [.. index.Entries.ToArray().Select(e => onlyRecent && !index.IsRacy(e) ? e : e with { Stamp = default })]);
        File.WriteAllBytes(path, IndexSample.Write(copy, version: 3));
        return path;
    }

    /// <summary>Writes a status like "git status --porcelain=v2 --branch".</summary>
    private static IEnumerable<string> Format(this TestRepository git, GitStatus status)
    {
        yield return $"# branch.oid {status.HeadId?.ToString() ?? "(initial)"}";
        yield return $"# branch.head {(status.Branch is { } branch ? branch.ToString()["refs/heads/".Length..] : "(detached)")}";
        if (status.Upstream is { } upstream)
        {
            var name = upstream.Name.ToString();
            yield return $"# branch.upstream {name[(name.IndexOf('/', 5) + 1)..]}";
            if (upstream.AheadBy is { } ahead)
            {
                yield return $"# branch.ab +{ahead} -{upstream.BehindBy}";
            }
        }

        var index = git.OpenIndex(git.Open().Format.HashAlgorithm).Read(IndexSample.Token);
        var none = new string('0', ObjectId.GetByteLength(index.Algorithm) * 2);
        foreach (var entry in status.Entries)
        {
            var path = Encoding.Latin1.GetString(entry.Path.Bytes);
            if (entry.WorkingTreeStatus is GitFileStatus.Untracked or GitFileStatus.Ignored)
            {
                yield return $"{(entry.WorkingTreeStatus == GitFileStatus.Untracked ? '?' : '!')} {path}";
            }
            else if (entry.Conflict != GitConflictKind.None)
            {
                var stages = Enumerable.Range(1, 3).Select(s => index.Find(entry.Path, s)).ToList();
                yield return $"u {GetText(entry.Conflict)} N... {string.Join(' ', stages.Select(s => GetMode(s?.Mode)))} {GetMode(entry.WorkingTreeMode)} "
                    + $"{string.Join(' ', stages.Select(s => s?.Id.ToString() ?? none))} {path}";
            }
            else
            {
                // Git shows what the index has if a file without any content was deleted.
                var known = entry is { IndexMode: GitFileMode.None, WorkingTreeStatus: GitFileStatus.Deleted } ? index.Find(entry.Path) : null;
                var knownHead = entry.HeadMode == GitFileMode.None ? known : null;
                yield return $"1 {GetText(entry.IndexStatus)}{GetText(entry.WorkingTreeStatus)} {(HasSubmodule(entry) ? "S" : "N")}... "
                    + $"{GetMode(knownHead?.Mode ?? entry.HeadMode)} {GetMode(known?.Mode ?? entry.IndexMode)} {GetMode(entry.WorkingTreeMode)} "
                    + $"{(knownHead?.Id ?? entry.HeadId)?.ToString() ?? none} {(known?.Id ?? entry.IndexId)?.ToString() ?? none} {path}";
            }
        }
    }

    private static bool HasSubmodule(GitStatusEntry entry) =>
        GitFileMode.Submodule == entry.HeadMode || GitFileMode.Submodule == entry.IndexMode || GitFileMode.Submodule == entry.WorkingTreeMode;

    private static string GetMode(GitFileMode? mode) => Convert.ToString((int)(mode ?? 0), 8).PadLeft(6, '0');

    private static string GetText(GitFileStatus status) => status switch
    {
        GitFileStatus.Unchanged => ".",
        GitFileStatus.Added => "A",
        GitFileStatus.Modified => "M",
        GitFileStatus.TypeChanged => "T",
        GitFileStatus.Deleted => "D",
        _ => status.ToString(),
    };

    private static string GetText(GitConflictKind kind) => kind switch
    {
        GitConflictKind.BothDeleted => "DD",
        GitConflictKind.AddedByUs => "AU",
        GitConflictKind.DeletedByThem => "UD",
        GitConflictKind.AddedByThem => "UA",
        GitConflictKind.DeletedByUs => "DU",
        GitConflictKind.BothAdded => "AA",
        _ => "UU",
    };
}
