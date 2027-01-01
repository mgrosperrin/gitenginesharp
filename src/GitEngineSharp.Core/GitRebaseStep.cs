namespace GitEngineSharp;

/// <summary>A line of a <see cref="GitRebasePlan"/>.</summary>
/// <param name="CommitId">The commit to apply, or an annotated tag. It cannot be a merge.</param>
/// <param name="Action">What to do with it.</param>
public sealed record GitRebaseStep(ObjectId CommitId, GitRebaseAction Action = GitRebaseAction.Pick)
{
    /// <summary>
    /// Another message, or null for the one that Git gives. With <see cref="GitRebaseAction.Squash"/> or <see cref="GitRebaseAction.Fixup"/>, it
    /// replaces that of the combined commit. As with "git commit -m", superfluous spaces and empty lines are removed, unless "commit.cleanup" says
    /// otherwise.
    /// </summary>
    /// <exception cref="ArgumentException">The message contains NUL.</exception>
    public string? Message { get; init => field = value is null ? null : Objects.GitText.PrepareMessage(value, nameof(value)); }
}
