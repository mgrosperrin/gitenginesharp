using GitEngineSharp.Repositories;

namespace GitEngineSharp.WorkingTree;

/// <summary>The files that a merge and similar operations leave in the directory of a worktree until they are finished.</summary>
/// <param name="location">The directories of the repository.</param>
internal sealed class OperationState(RepositoryLocation location)
{
    /// <summary>Refuses to leave a branch in the middle of an operation that would not know it. As in Git, a bisection does not matter.</summary>
    /// <exception cref="GitException">An operation is in progress.</exception>
    public void ThrowIfInProgress()
    {
        var operations = OperationFinder.Find(location) & ~GitOperations.Bisect;
        if (operations != GitOperations.None)
        {
            throw new GitException($"An operation is in progress in the working directory: {operations}. Finish it or abort it first.");
        }
    }

    /// <summary>Refuses to continue during a merge.</summary>
    /// <exception cref="GitException">There is one.</exception>
    public void ThrowIfMerging()
    {
        if (Path.Exists(GetPath("MERGE_HEAD")))
        {
            throw new GitException("A merge is in progress in the working directory. Finish it or abort it first.");
        }
    }

    /// <summary>Refuses to forget the changes that "git merge --autostash" has set aside: Git would keep them in its stash.</summary>
    /// <exception cref="GitException">There are some.</exception>
    public void ThrowIfStashed()
    {
        if (new FileInfo(GetPath("MERGE_AUTOSTASH")) is { Exists: true, Length: > 0 })
        {
            throw new GitException("'git merge --autostash' has set changes aside, which would be lost. Abort or finish this merge with Git first.");
        }
    }

    /// <summary>Forgets what would be the message of the next commit.</summary>
    public void RemoveMessages() => Remove("MERGE_MSG", "MERGE_MODE", "MERGE_RR", "SQUASH_MSG", "AUTO_MERGE");

    /// <summary>Forgets a merge, or the commit that a cherry-pick or a revert is applying.</summary>
    public void RemoveMerge()
    {
        // The list of the next commits is only useful if there are some.
        if ((Path.Exists(GetPath("CHERRY_PICK_HEAD")) || Path.Exists(GetPath("REVERT_HEAD"))) && !HasNextCommit())
        {
            var sequencer = GetPath("sequencer");
            if (new DirectoryInfo(sequencer) is { Exists: true, LinkTarget: null })
            {
                Directory.Delete(sequencer, recursive: true);
            }
        }

        Remove("CHERRY_PICK_HEAD", "REVERT_HEAD", "MERGE_HEAD");
        RemoveMessages();
    }

    private bool HasNextCommit()
    {
        const int MaxLineCount = 2;
        try
        {
            return File.ReadLines(GetPath("sequencer/todo")).Take(MaxLineCount).Count() == MaxLineCount;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }

    private void Remove(params ReadOnlySpan<string> names)
    {
        foreach (var name in names)
        {
            File.Delete(GetPath(name));
        }
    }

    private string GetPath(string name) => Path.Join(location.GitDirectory, name);
}
