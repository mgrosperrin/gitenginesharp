namespace GitEngineSharp;

/// <summary>What to retrieve from a server.</summary>
public sealed class GitFetchOptions
{
    /// <summary>A <see cref="Depth"/> that retrieves all the history, even if it was truncated before.</summary>
    public const int UnlimitedDepth = int.MaxValue;

    /// <summary>
    /// The short names of the branches, such as "main", or null for all of them. A clone on the disk remembers this choice in its
    /// configuration, as Git does. In memory, it must be given again to each fetch.
    /// </summary>
    public IReadOnlyCollection<string>? Branches { get; init; }

    /// <summary>
    /// How many commits to have from the tip of each branch, or null to have all the history. A repository whose history is already
    /// truncated keeps its limits if this is null: see <see cref="UnlimitedDepth"/>.
    /// </summary>
    public int? Depth { get; init; }

    /// <summary>
    /// Which tags to retrieve, or null to follow the configuration of the repository ("remote.origin.tagOpt"), and
    /// <see cref="GitTagFetchMode.Following"/> if there is none.
    /// </summary>
    public GitTagFetchMode? Tags { get; init; }

    /// <summary>
    /// Whether to forget the branches that no longer exist on the server, or null to follow the configuration of the repository
    /// ("remote.origin.prune", then "fetch.prune"). By default, they are kept. Without effect if <see cref="Branches"/> is used.
    /// </summary>
    public bool? Prune { get; init; }

    /// <summary>
    /// The name of the server, under which its branches are stored: "refs/remotes/origin/main". If the repository is on the disk, this is
    /// also the name under which its configuration describes the server. By default, <see cref="GitRemote.Name"/>. If this is null too, a
    /// clone and a repository in memory use "origin", and a repository on the disk stores no branch.
    /// </summary>
    public string? RemoteName { get; init; }

    /// <summary>
    /// The largest pack to accept, in bytes: 2 GB by default. If the repository is in memory, so is the pack. The index of the pack needs
    /// memory in any case.
    /// </summary>
    public long MaxPackLength { get; init; } = 2L * 1024 * 1024 * 1024;
}
