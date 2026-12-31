namespace GitEngineSharp;

/// <summary>The state of a branch of a remote repository when it was read. A push fails if it has changed since.</summary>
public sealed class GitBranchTip
{
    internal GitBranchTip(string branchName, GitPath referenceName, ObjectId? commitId, GitHashAlgorithm hashAlgorithm)
    {
        BranchName = branchName;
        ReferenceName = referenceName;
        CommitId = commitId;
        HashAlgorithm = hashAlgorithm;
    }

    /// <summary>The short name of the branch, such as "main".</summary>
    public string BranchName { get; }

    /// <summary>The full name of the reference, such as "refs/heads/main".</summary>
    public GitPath ReferenceName { get; }

    /// <summary>The last commit of the branch, or null if the branch does not exist.</summary>
    public ObjectId? CommitId { get; }

    /// <summary>The hash algorithm of the repository, which all the objects sent to it must use.</summary>
    public GitHashAlgorithm HashAlgorithm { get; }
}
