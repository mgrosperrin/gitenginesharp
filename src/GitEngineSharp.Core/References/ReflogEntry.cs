namespace GitEngineSharp.References;

/// <summary>A move of a reference.</summary>
/// <param name="OldId">The previous object, or the null ID if the reference did not exist.</param>
/// <param name="NewId">The new object, or the null ID if the reference was deleted.</param>
/// <param name="Committer">Who has moved it and when.</param>
/// <param name="Message">The reason, which can be empty.</param>
internal sealed record ReflogEntry(ObjectId OldId, ObjectId NewId, GitIdentity Committer, string Message);
