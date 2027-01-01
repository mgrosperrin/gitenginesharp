using System.Text;
using GitEngineSharp.Diff;

namespace GitEngineSharp.Replaying;

/// <summary>
/// Recognizes commits that make the same changes, as "git patch-id" does: whitespace and line numbers do not count. Two commits that change nothing are
/// also the same.
/// </summary>
internal sealed class PatchIdentifier(GitRepository repository)
{
    private const int ContextLines = 3;

    /// <summary>Finds the files that a commit without several parents changes.</summary>
    public GitFileChanges GetChanges(GitCommit commit, CancellationToken cancellationToken)
    {
        ObjectId? parent = commit.ParentIds.Count == 0 ? null : commit.ParentIds[0];
        return repository.GetChanges(parent, commit.Id, cancellationToken: cancellationToken);
    }

    /// <summary>Identifies the names and the modes of the files only. Different values are enough to tell that the changes are different.</summary>
    public static string GetSummary(GitFileChanges changes)
    {
        using var hash = new PatchHash();
        foreach (var change in changes)
        {
            AppendNames(hash, change);
        }

        return hash.Finish();
    }

    /// <summary>Identifies all the changes.</summary>
    public string GetId(GitFileChanges changes, CancellationToken cancellationToken)
    {
        using var hash = new PatchHash();
        foreach (var change in changes)
        {
            AppendNames(hash, change);
            var (oldContent, newContent) = (Read(change.Old, cancellationToken), Read(change.New, cancellationToken));
            if (oldContent is { } before && newContent is { } after && !GitTextDiff.IsBinary(before.Span) && !GitTextDiff.IsBinary(after.Span))
            {
                hash.Append("text"u8);
                GitTextDiff.Compare(before, after, cancellationToken: cancellationToken).WriteHunks(hash, ContextLines, cancellationToken);
            }
            else
            {
                hash.Append(Encoding.ASCII.GetBytes($"binary {change.Old?.Id} {change.New?.Id}"));
            }
        }

        return hash.Finish();
    }

    private static void AppendNames(PatchHash hash, GitFileChange change)
    {
        hash.Append(change.Path.Bytes);
        hash.Append(Encoding.ASCII.GetBytes($"\0{change.Old?.Mode}\0{change.New?.Mode}\0"));
    }

    /// <summary>Reads a version of a file, or gives null if it is too large to be compared line by line.</summary>
    private ReadOnlyMemory<byte>? Read(GitFileVersion? version, CancellationToken cancellationToken) => version switch
    {
        null => ReadOnlyMemory<byte>.Empty,
        { Mode: GitFileMode.Submodule } submodule => Encoding.ASCII.GetBytes($"Subproject commit {submodule.Id}\n"),
        { } file => repository.ReadLength(file.Id) > GitTextDiff.MaxContentLength ? null : repository.ReadBlob(file.Id, cancellationToken).Content,
    };
}
