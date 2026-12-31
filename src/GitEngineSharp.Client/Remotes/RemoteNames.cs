using GitEngineSharp.Configuration;
using GitEngineSharp.Fetching;

namespace GitEngineSharp.Remotes;

/// <summary>Chooses a server among those of the configuration of a repository, like Git.</summary>
internal static class RemoteNames
{
    /// <summary>Gives the names of the servers to fetch from and to push to.</summary>
    /// <param name="repository">The repository.</param>
    /// <param name="name">The name that the application chose for both, or null.</param>
    /// <exception cref="GitException">The configuration is invalid.</exception>
    public static (string Fetch, string Push) Find(GitRepository repository, string? name)
    {
        if (name is not null)
        {
            return (name, name);
        }

        var configuration = repository.Configuration!;
        var branch = repository.FindReference("HEAD")?.SymbolicTarget is { } head && head.Bytes.StartsWith("refs/heads/"u8)
            ? $"branch.{head.ToString()["refs/heads/".Length..]}"
            : null;
        var fetch = GetValue(branch is null ? null : $"{branch}.remote") ?? FindOnly(configuration) ?? FetchSettings.DefaultRemoteName;
        return (fetch, GetValue(branch is null ? null : $"{branch}.pushremote") ?? GetValue("remote.pushdefault") ?? fetch);

        string? GetValue(string? key) => key is not null && configuration.GetString(key) is { Length: > 0 } value ? value : null;
    }

    /// <summary>Gives the URLs of a server. There is at least one.</summary>
    /// <exception cref="GitException">There is no such server.</exception>
    public static IReadOnlyList<string> GetUrls(GitConfiguration configuration, string name, bool isPush) =>
        (isPush ? RemoteUrls.GetPushUrls(configuration, name) : RemoteUrls.GetFetchUrls(configuration, name)) is { Count: > 0 } urls
            ? urls
            : throw new GitException($"The configuration of the repository has no URL for the remote '{Show(name)}'.");

    /// <summary>The name can be a URL, since "branch.main.remote" accepts one.</summary>
    private static string Show(string name) => UntrustedText.Neutralize(Features.RemoteUrl.RemoveCredentials(name));

    /// <summary>Gives the only server of the configuration, or null if there are none or several.</summary>
    private static string? FindOnly(GitConfiguration configuration)
    {
        const string Section = "remote.";
        var names = configuration.Entries
            .Where(e => e.Key.StartsWith(Section, StringComparison.Ordinal) && e.Key.LastIndexOf('.') > Section.Length)
            .Select(e => e.Key[Section.Length..e.Key.LastIndexOf('.')])
            .Distinct()
            .Take(2)
            .ToList();
        return names.Count == 1 ? names[0] : null;
    }
}
