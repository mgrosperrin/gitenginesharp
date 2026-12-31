namespace GitEngineSharp;

/// <summary>The state of a working tree, like "git status". It is not updated afterwards.</summary>
/// <remarks>
/// Renamed files are not detected: they are a deleted file and an added one, as with "git status --no-renames". Whether the files of a
/// submodule changed is not examined: see <see cref="GitFileStatus.NotExamined"/>. The settings "submodule.*.ignore", also in ".gitmodules",
/// and "diff.ignoreSubmodules" apply.
/// </remarks>
public sealed class GitStatus
{
    internal GitStatus()
    {
    }

    /// <summary>The full name of the current branch, such as "refs/heads/main", or null if "HEAD" directly designates a commit.</summary>
    public GitPath? Branch { get; internal init; }

    /// <summary>The last commit, or null if there is none yet.</summary>
    public ObjectId? HeadId { get; internal init; }

    /// <summary>The branch that the current one follows, or null if there is none.</summary>
    public GitUpstreamStatus? Upstream { get; internal init; }

    /// <summary>The operations that are not finished.</summary>
    public GitOperations Operations { get; internal init; }

    /// <summary>
    /// The paths that changed or are not tracked, sorted. A file that was removed from the index but not from the working tree gives two
    /// entries: a deleted one and an untracked one.
    /// </summary>
    public required IReadOnlyList<GitStatusEntry> Entries { get; init; }

    /// <summary>
    /// Whether nothing was found, apart from ignored files. Untracked files only count if they were asked for. False if there is a submodule
    /// that was not examined, since it could have changed.
    /// </summary>
    public bool IsClean => Entries.All(e => e.WorkingTreeStatus == GitFileStatus.Ignored);
}
