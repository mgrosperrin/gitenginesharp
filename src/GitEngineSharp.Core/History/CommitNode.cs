namespace GitEngineSharp.History;

/// <summary>What a walk needs from a commit.</summary>
/// <param name="Id">The commit.</param>
/// <param name="TreeId">Its root directory.</param>
/// <param name="ParentIds">Its parents, except if they are not in the repository.</param>
/// <param name="Date">When it was created, in seconds.</param>
/// <param name="IsTruncated">Whether it has parents that are not in the repository.</param>
internal sealed record CommitNode(ObjectId Id, ObjectId TreeId, ObjectId[] ParentIds, long Date, bool IsTruncated);
