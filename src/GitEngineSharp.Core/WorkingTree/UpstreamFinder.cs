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
    /// <exception cref="GitException">An object or a reference is invalid.</exception>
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

    private static string? FindName(GitConfiguration configuration, string branch)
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

        // The branch of another branch of the same repository.
        if (remote == ".")
        {
            return source.StartsWith("refs/", StringComparison.Ordinal) ? source : BranchPrefix + source;
        }

        // As in Git, a rule that excludes the branch from the fetch changes nothing here.
        return configuration.GetAll($"remote.{remote}.fetch")
            .Select(e => Convert(e.Value?.TrimStart('+') ?? "", source))
            .FirstOrDefault(n => n is not null);
    }

    /// <summary>Gives the local name of a reference of the server according to a rule such as "refs/heads/*:refs/remotes/origin/*".</summary>
    private static string? Convert(string rule, string source)
    {
        var separator = rule.LastIndexOf(':');
        return separator >= 0 && separator < rule.Length - 1 && Match(rule[..separator], source) is { } match
            ? rule[(separator + 1)..].Replace("*", match, StringComparison.Ordinal)
            : null;
    }

    /// <summary>Gives what the "*" of a pattern stands for in a name, or null if the name does not match.</summary>
    private static string? Match(string pattern, string name)
    {
        var star = pattern.IndexOf('*', StringComparison.Ordinal);
        if (star < 0)
        {
            return pattern == name ? "" : null;
        }

        var end = pattern[(star + 1)..];
        return name.Length >= star + end.Length
            && name.StartsWith(pattern[..star], StringComparison.Ordinal)
            && name.EndsWith(end, StringComparison.Ordinal)
            ? name[star..^end.Length]
            : null;
    }
}
