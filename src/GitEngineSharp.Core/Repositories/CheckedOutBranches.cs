using System.Text;
using GitEngineSharp.Configuration;
using GitEngineSharp.Files;
using GitEngineSharp.References;

namespace GitEngineSharp.Repositories;

/// <summary>
/// Finds the branches that the files of a worktree come from. If a fetch changed one of them, its files would seem to undo the new commits.
/// </summary>
internal static class CheckedOutBranches
{
    private const int MaxFileLength = 1024 * 1024;

    /// <summary>Gives the branches of all the worktrees, with the directory of each worktree in the repository.</summary>
    /// <exception cref="GitException">The state of a worktree is invalid.</exception>
    public static Dictionary<GitPath, string> Find(DiskRepository repository, DiskReferenceStore references)
    {
        var result = new Dictionary<GitPath, string>();
        var common = repository.Location.CommonDirectory;
        var isBare = repository.Location.IsLinkedWorktree
            ? RepositoryFormat.Read(new RepositoryLocation(common, common, null, null, null, common)).IsBare == true
            : repository.WorkTree is null;
        if (!isBare)
        {
            Add(common, repository.Location.IsLinkedWorktree ? "main-worktree/HEAD" : "HEAD");
        }

        var worktrees = Path.Join(common, "worktrees");
        if (Directory.Exists(worktrees))
        {
            foreach (var directory in Directory.EnumerateDirectories(worktrees))
            {
                Add(directory, $"worktrees/{Path.GetFileName(directory)}/HEAD");
            }
        }

        return result;

        void Add(string directory, string head)
        {
            if (references.Read(head)?.Target is { } branch)
            {
                result.TryAdd(branch, directory);
            }

            // During these operations, "HEAD" does not designate the branch, but it comes back at the end.
            foreach (var file in new[] { "rebase-merge/head-name", "rebase-apply/head-name", "BISECT_START" })
            {
                if (ReadLine(Path.Join(directory, file)) is { Length: > 0 } name)
                {
                    result.TryAdd(name.StartsWith("refs/", StringComparison.Ordinal) ? name : "refs/heads/" + name, directory);
                }
            }
        }
    }

    private static string? ReadLine(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        FileOwner.ThrowIfNotOrdinaryFile(path);
        return ConfigurationLoader.ReadFile(path, MaxFileLength) is { } content ? Encoding.UTF8.GetString(content).TrimEnd('\n', '\r') : null;
    }
}
