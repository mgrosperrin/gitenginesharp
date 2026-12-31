using GitEngineSharp.Configuration;
using GitEngineSharp.Protocol;
using GitEngineSharp.References;

namespace GitEngineSharp.Fetching;

/// <summary>The references of a server that can be of use, in its order. Those whose name is invalid are ignored, as in Git.</summary>
internal sealed class ServerReferences
{
    private readonly Dictionary<GitPath, RemoteReference> _byName;

    private ServerReferences(IEnumerable<RemoteReference> references)
    {
        var valid = references
            .Where(r => r.Name == "HEAD" || (r.Id is not null && r.Name.Bytes.StartsWith("refs/"u8) && ReferenceNameRules.IsValid(r.Name.Bytes)))
            .ToList();
        _byName = valid.ToDictionary(r => r.Name);
        Head = _byName.GetValueOrDefault("HEAD");
        All = [.. valid.Where(r => r.Id is not null)];
    }

    /// <summary>The current branch of the server, or null if it does not say it. The branch may not exist.</summary>
    public RemoteReference? Head { get; }

    /// <summary>The references that designate an object.</summary>
    public IReadOnlyList<RemoteReference> All { get; }

    /// <summary>Asks the server for its references.</summary>
    /// <param name="session">The connection.</param>
    /// <param name="prefixes">The start of the names. The server can give others.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    public static async ValueTask<ServerReferences> ReadAsync(
        FetchSession session, IEnumerable<GitPath> prefixes, CancellationToken cancellationToken) =>
        new(await session.ListReferencesAsync([.. prefixes.Distinct()], cancellationToken).ConfigureAwait(false));

    public RemoteReference? Find(GitPath name) => _byName.GetValueOrDefault(name) is { Id: not null } reference ? reference : null;

    /// <summary>Finds what a name designates, even if it is incomplete.</summary>
    public RemoteReference? FindShort(GitPath name) => Refspec.GetFullNames(name).Select(Find).FirstOrDefault(r => r is not null);

    /// <summary>Finds a branch from its short name.</summary>
    /// <exception cref="GitException">The branch does not exist.</exception>
    public RemoteReference GetBranch(string name) =>
        Find("refs/heads/" + name) ?? throw new GitException($"The branch '{UntrustedText.Neutralize(name)}' does not exist on the server.");
}
