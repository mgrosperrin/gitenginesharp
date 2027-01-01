namespace GitEngineSharp;

/// <summary>
/// What a rebase will do, like the list that "git rebase --interactive" opens in an editor. Change <see cref="Steps"/> to remove, reorder, combine
/// or reword commits.
/// </summary>
/// <param name="OntoId">The commit that receives the other ones, or an annotated tag.</param>
/// <param name="Steps">The commits to apply, the oldest one first.</param>
public sealed record GitRebasePlan(ObjectId OntoId, IReadOnlyList<GitRebaseStep> Steps)
{
    /// <summary>The merges that were left out, as with "git rebase" without "--rebase-merges": only the commits that they merge are applied.</summary>
    public IReadOnlyList<ObjectId> MergeIds { get; init; } = [];

    /// <summary>The commits that were left out because the other branch has one with the same changes, possibly at other lines.</summary>
    public IReadOnlyList<ObjectId> AppliedIds { get; init; } = [];
}
