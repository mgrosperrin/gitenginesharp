using System.Text.Unicode;

namespace GitEngineSharp.References;

/// <summary>The upstream branch that "branch.autoSetupMerge" gives to a branch created from the current one.</summary>
/// <param name="Section">The start of the names of the settings of the new branch.</param>
/// <param name="Remote">The name of the server, or "." for this repository.</param>
/// <param name="Sources">The full names of the branches to merge.</param>
/// <param name="IsInherited">Whether they are copied from the current branch. Git then never considers that they are local.</param>
internal sealed record BranchTracking(string Section, string Remote, IReadOnlyList<string> Sources, bool IsInherited)
{
    private const string BranchPrefix = "refs/heads/";

    /// <summary>Finds what to configure.</summary>
    /// <param name="configuration">The configuration of the repository.</param>
    /// <param name="branch">The full name of the new branch.</param>
    /// <param name="head">The current branch.</param>
    /// <returns>The settings, or null if there are none, which is the default for a local branch.</returns>
    /// <exception cref="GitException">The configuration is invalid, or the name of the current branch is not valid UTF-8.</exception>
    public static BranchTracking? Find(GitConfiguration configuration, GitPath branch, GitReference head)
    {
        const string Key = "branch.autoSetupMerge";
        var mode = configuration.GetString(Key);
        if (mode is not ("always" or "inherit") || head.SymbolicTarget is not { } current || !current.Bytes.StartsWith("refs/heads/"u8))
        {
            return null;
        }

        if (!Utf8.IsValid(current.Bytes))
        {
            throw new GitException(
                $"'{Key}' cannot be applied: the name of the current branch '{UntrustedText.Neutralize(current.ToString())}' is not valid UTF-8.");
        }

        var section = GetSection(branch);
        if (mode == "always")
        {
            return new BranchTracking(section, ".", [current.ToString()], IsInherited: false);
        }

        var currentSection = GetSection(current);
        var sources = configuration.GetAll($"{currentSection}.merge").Select(e => e.Value).OfType<string>().ToList();
        return configuration.GetString($"{currentSection}.remote") is { } remote && sources.Count > 0
            ? new BranchTracking(section, remote, sources, IsInherited: true)
            : null;
    }

    /// <summary>Gives the start of the names of the settings of a branch, such as "branch.main".</summary>
    public static string GetSection(GitPath branch) => $"branch.{branch.ToString()[BranchPrefix.Length..]}";

    /// <summary>Writes the settings.</summary>
    /// <exception cref="GitException">Another program is changing the configuration, or it is invalid.</exception>
    public void Write(GitConfiguration configuration)
    {
        // Settings can remain from a previous branch with the same name.
        configuration.Remove($"{Section}.remote");
        configuration.Remove($"{Section}.merge");
        configuration.Add($"{Section}.remote", Remote);
        foreach (var source in Sources)
        {
            configuration.Add($"{Section}.merge", source);
        }

        if (configuration.GetString("branch.autoSetupRebase") is var rebase && (rebase == "always" || rebase == (IsInherited ? "remote" : "local")))
        {
            configuration.Remove($"{Section}.rebase");
            configuration.Add($"{Section}.rebase", "true");
        }
    }
}
