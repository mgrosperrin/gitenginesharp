namespace GitEngineSharp.Protocol;

/// <summary>A reference of a server. Its name is not validated.</summary>
/// <param name="Name">The full name, such as "refs/heads/main" or "HEAD".</param>
/// <param name="Id">The object it designates, or null for "HEAD" if its branch does not exist yet.</param>
/// <param name="SymbolicTarget">The reference to which it points, if the server says so.</param>
/// <param name="PeeledId">For an annotated tag, the object that is tagged.</param>
internal sealed record RemoteReference(GitPath Name, ObjectId? Id, GitPath? SymbolicTarget = null, ObjectId? PeeledId = null);
