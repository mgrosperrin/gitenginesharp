namespace GitEngineSharp;

/// <summary>The tag from which a commit is the closest.</summary>
/// <param name="Tag">The reference of the tag, such as "refs/tags/v1.0.0".</param>
/// <param name="CommitId">The commit that the tag designates.</param>
/// <param name="Distance">The number of commits since the tag: those that are not in the history of the tag. 0 if the commit has the tag.</param>
public sealed record GitNearestTag(GitReference Tag, ObjectId CommitId, int Distance);
