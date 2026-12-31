using GitEngineSharp.Configuration;
using GitEngineSharp.References;

namespace GitEngineSharp.Fetching;

/// <summary>
/// Changes the symbolic reference that remembers the current branch of a server, such as "refs/remotes/origin/HEAD", as
/// "remote.origin.followRemoteHEAD" and "fetch.followRemoteHEAD" say.
/// </summary>
internal sealed class RemoteHead
{
    private const string Warn = "warn";
    private const string WarnUnlessPrefix = "warn-if-not-";

    private readonly string _setting;
    private readonly string _remoteName;
    private readonly bool _isMirror;

    private RemoteHead(string setting, string remoteName, bool isMirror) => (_setting, _remoteName, _isMirror) = (setting, remoteName, isMirror);

    /// <summary>Reads the settings, or returns null if the reference must never change.</summary>
    /// <param name="configuration">The configuration.</param>
    /// <param name="remoteName">The name of the server.</param>
    /// <exception cref="GitInvalidDataException">The setting is invalid. Git ignores it with a warning.</exception>
    public static RemoteHead? Read(GitConfiguration configuration, string remoteName)
    {
        var remoteKey = $"remote.{remoteName}.followRemoteHEAD";
        var hasOwn = configuration.GetAll(remoteKey).Count > 0;
        var key = hasOwn ? remoteKey : "fetch.followRemoteHEAD";
        var setting = configuration.GetAll(key) is [.., var last] ? last.Value ?? "" : "create";
        if (setting is not ("create" or "always" or "never" or Warn)
            && !(hasOwn && setting.StartsWith(WarnUnlessPrefix, StringComparison.Ordinal)))
        {
            throw new GitInvalidDataException(
                $"The value '{UntrustedText.Neutralize(setting)}' of the configuration '{UntrustedText.Neutralize(key)}' is invalid.");
        }

        var isMirror = configuration.GetBoolean("core.bare") == true && configuration.GetBoolean($"remote.{remoteName}.mirror") == true;
        return setting == "never" ? null : new RemoteHead(setting, remoteName, isMirror);
    }

    /// <summary>Changes the reference if needed, once the branches of the server are stored.</summary>
    /// <param name="references">The references of the repository.</param>
    /// <param name="server">Those of the server.</param>
    /// <returns>
    /// The change, or null. A failure is a rejection, since the fetch itself has succeeded. So is the warning that the configuration asks for.
    /// </returns>
    public GitReferenceUpdate? Update(IReferenceStore references, ServerReferences server)
    {
        if (server.FindCurrentBranch() is not { } branch)
        {
            return null;
        }

        // The current branch of a mirror is that of the server.
        GitPath name = _isMirror ? "HEAD" : $"refs/remotes/{_remoteName}/HEAD";
        var target = _isMirror
            ? branch.Name
            : new GitPath((byte[])[.. new GitPath($"refs/remotes/{_remoteName}/").Bytes, .. branch.Name.Bytes["refs/heads/".Length..]]);
        if (target == name)
        {
            // A branch named "HEAD": the reference would designate itself.
            return null;
        }

        ObjectId? oldId = null;
        ObjectId? newId = null;
        try
        {
            newId = references.Find(target)?.TargetId;
            if (newId is null && !_isMirror)
            {
                return null;
            }

            var old = references.Read(name);
            oldId = references.Find(name)?.TargetId;
            if (old?.Target == target)
            {
                return null;
            }

            if (old is not null && !_isMirror && _setting != "always")
            {
                return IsWarned(branch.Name)
                    ? new GitReferenceUpdate(
                        name, oldId, newId, GitReferenceUpdateStatus.Rejected, $"The current branch of the server is now '{Show(branch.Name)}'.")
                    : null;
            }

            references.Update(
                [new ReferenceUpdate(name, ReferenceValue.To(target)) { FollowsSymbolic = false, Message = "fetch" }], null, CancellationToken.None);
            return new GitReferenceUpdate(name, oldId, newId, old is null ? GitReferenceUpdateStatus.Created : GitReferenceUpdateStatus.Updated);
        }
        catch (Exception e) when (e is GitException or IOException or UnauthorizedAccessException)
        {
            return new GitReferenceUpdate(name, oldId, newId, GitReferenceUpdateStatus.Rejected, e.Message);
        }
    }

    private static string Show(GitPath name) => UntrustedText.Neutralize(name.ToString());

    private bool IsWarned(GitPath branch) => _setting == Warn
        || (_setting.StartsWith(WarnUnlessPrefix, StringComparison.Ordinal) && branch != "refs/heads/" + _setting[WarnUnlessPrefix.Length..]);
}
