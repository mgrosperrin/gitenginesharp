using System.Text;
using GitEngineSharp.Attributes;
using GitEngineSharp.Diff;
using GitEngineSharp.Merging;

namespace GitEngineSharp.Replaying;

/// <summary>
/// Recognizes commits that make the same changes, as "git patch-id" does: whitespace and line numbers do not count, except in binary files.
/// </summary>
/// <param name="repository">The repository.</param>
/// <param name="treeId">The tree whose attributes tell which files are binary.</param>
internal sealed class PatchIdentifier(GitRepository repository, ObjectId treeId)
{
    private const int ContextLines = 3;

    private static readonly GitDiffOptions WithoutRenames = new() { RenameDetection = GitRenameDetection.None };

    private readonly AttributeReader _attributes =
        CommitMerger.CreateAttributes(repository, treeId, new MergeSettings(repository, new GitTreeMergeOptions()));

    /// <summary>Finds the files that a commit without several parents changes.</summary>
    public GitFileChanges GetChanges(GitCommit commit, CancellationToken cancellationToken)
    {
        ObjectId? parent = commit.ParentIds.Count == 0 ? null : commit.ParentIds[0];
        return repository.GetChanges(parent, commit.Id, WithoutRenames, cancellationToken);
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
            if (oldContent is { } before && newContent is { } after && IsText(change.Path, before, after))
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

    private bool IsText(GitPath path, ReadOnlyMemory<byte> before, ReadOnlyMemory<byte> after)
    {
        var attribute = _attributes.Get(path)["diff"];
        var key = $"diff.{attribute.Text}.binary";
        var isBinary = attribute.State == AttributeState.Value && !"auto".Equals(repository.Configuration?.GetString(key), StringComparison.OrdinalIgnoreCase)
            ? repository.Configuration?.GetBoolean(key)
            : null;
        return attribute.State switch
        {
            AttributeState.Set => true,
            AttributeState.Unset => false,
            _ => isBinary is { } value ? !value : !GitTextDiff.IsBinary(before.Span) && !GitTextDiff.IsBinary(after.Span),
        };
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
