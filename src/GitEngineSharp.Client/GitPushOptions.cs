namespace GitEngineSharp;

/// <summary>How to push a branch of a repository.</summary>
public sealed record GitPushOptions
{
    /// <summary>The short name of the branch on the server, or null if it is the same as in the repository.</summary>
    public string? RemoteBranchName { get; init; }

    /// <summary>
    /// The commit that the branch of the server must designate, to replace its history like "git push --force-with-lease", or null to only
    /// add commits. <b>Commits that only this branch had are lost.</b> Give the commit that you know, such as that of
    /// "refs/remotes/origin/main" when you began to rewrite the history: it is what protects the commits that someone else has pushed in
    /// the meantime.
    /// </summary>
    public ObjectId? ReplacedCommitId { get; init; }

    /// <summary>
    /// The name of the server in the repository, such as "origin": the local reference "refs/remotes/origin/main" then follows the branch.
    /// By default, <see cref="GitRemote.PushName"/>. If this is null too, no local reference changes, as with "git push" and a URL.
    /// </summary>
    public string? RemoteName { get; init; }
}
