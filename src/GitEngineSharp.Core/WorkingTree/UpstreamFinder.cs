using GitEngineSharp.Configuration;
using GitEngineSharp.History;
using GitEngineSharp.References;
using GitEngineSharp.Repositories;

namespace GitEngineSharp.WorkingTree;

/// <summary>Finds the branch that another one follows, and compares their histories.</summary>
internal static class UpstreamFinder
{
    private const string BranchPrefix = "refs/heads/";

    /// <summary>Finds the state of the upstream branch.</summary>
    /// <param name="configuration">The configuration of the repository.</param>
    /// <param name="objects">The objects.</param>
    /// <param name="references">The references.</param>
    /// <param name="branch">The full name of the branch.</param>
    /// <param name="commitId">Its commit, or null if there is none yet.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The state, or null if the configuration defines no upstream branch that a fetch would store.</returns>
    /// <exception cref="GitException">An object, a reference, a rule of the remote or the name of the upstream branch is invalid.</exception>
    public static GitUpstreamStatus? Find(
        GitConfiguration configuration,
        IObjectStore objects,
        IReferenceStore references,
        GitPath branch,
        ObjectId? commitId,
        CancellationToken cancellationToken)
    {
        if (FindName(configuration, branch.ToString()) is not { } name)
        {
            return null;
        }

        var targetId = references.Find(name)?.TargetId;
        if (targetId is not { } upstream || commitId is not { } current)
        {
            return new GitUpstreamStatus(name, targetId, null, null);
        }

        try
        {
            return new GitUpstreamStatus(name, upstream, Count(current, upstream), Count(upstream, current));
        }
        catch (GitTruncatedHistoryException)
        {
            return new GitUpstreamStatus(name, upstream, null, null);
        }

        int Count(ObjectId tip, ObjectId excluded) =>
            tip == excluded ? 0
            : new HistoryWalker(new CommitGraph(objects), [tip], new GitHistoryOptions { Excluded = [excluded] }, cancellationToken)
                .Walk(cancellationToken)
                .Count();
    }

    /// <summary>Gives the full name of the upstream branch, or null if the configuration defines none that a fetch would store.</summary>
    /// <exception cref="GitException">The name or a rule of the remote is invalid.</exception>
    public static GitPath? FindName(GitConfiguration configuration, string branch)
    {
        if (!branch.StartsWith(BranchPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        var key = $"branch.{branch[BranchPrefix.Length..]}";
        var remote = configuration.GetString($"{key}.remote");
        if (remote is null || configuration.GetAll($"{key}.merge") is not [{ Value: { } source }, ..])
        {
            return null;
        }

        var name = remote == "."
            ? source.StartsWith("refs/", StringComparison.Ordinal) ? source : BranchPrefix + source
            : FindTrackingName(configuration, remote, source);
        return name is null || ReferenceNameRules.IsValid(name.Value.Bytes) ? name
            : throw new GitInvalidDataException($"The name of the upstream branch '{UntrustedText.Neutralize(name.Value.ToString())}' is invalid.");
    }

    /// <summary>Gives the name under which a fetch would store a branch of the server.</summary>
    private static GitPath? FindTrackingName(GitConfiguration configuration, string remote, string source)
    {
        // As in Git, a rule that excludes the branch from the fetch changes nothing here. A rule for an object cannot designate a branch.
        foreach (var entry in configuration.GetAll($"remote.{remote}.fetch"))
        {
            var rule = entry.Value ?? "";
            if (!Refspec.DesignatesObject(rule) && Refspec.Parse(rule).GetDestination(source) is { } name)
            {
                return name;
            }
        }

        return null;
    }
}
