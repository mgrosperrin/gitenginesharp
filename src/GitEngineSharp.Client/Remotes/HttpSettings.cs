using GitEngineSharp.Configuration;
using GitEngineSharp.Features;

namespace GitEngineSharp.Remotes;

/// <summary>
/// Finds the settings "http.*" of Git that would change how to reach a server. They are not applied: the application configures its own
/// <see cref="HttpClient"/> instead. Their values are never shown, since some of them are secrets.
/// </summary>
internal static class HttpSettings
{
    private const string Advice = "Supply a client that has this setting, with GitHttpOptions.HttpClient.";

    private static readonly string[] Names =
    [
        "proxy", "extraheader", "sslcert", "sslkey", "sslcainfo", "sslcapath", "cookiefile", "curloptresolve", "pinnedpubkey", "sslversion", "sslcipherlist",
    ];

    /// <summary>Records the first setting that cannot be ignored.</summary>
    /// <param name="configuration">The configuration.</param>
    /// <param name="url">The URL of the server, without credentials.</param>
    /// <param name="userName">The name of the user in the URL, or null.</param>
    /// <param name="remoteName">The name of the server in the configuration, or null.</param>
    /// <param name="support">The operation.</param>
    /// <exception cref="GitException">The configuration is invalid.</exception>
    public static void Check(GitConfiguration configuration, Uri url, string? userName, string? remoteName, OperationSupport support)
    {
        var proxy = remoteName is null ? null : configuration.GetAll($"remote.{remoteName}.proxy") is [.., var last] ? last : null;
        if (proxy is { Value: { Length: > 0 } })
        {
            Require(proxy);
        }

        foreach (var name in Names.Where(n => n != "proxy" || proxy is null))
        {
            // On Windows, the installer of Git itself designates the authorities that it supplies. The system has its own.
            if (Find(configuration, name, url, userName) is { Value.Length: > 0 } entry
                && !(name is "sslcainfo" or "sslcapath" && entry.Level == GitConfigurationLevel.System))
            {
                Require(entry);
            }
        }

        if (Find(configuration, "followredirects", url, userName) is { } redirects && IsFalse(redirects.Value))
        {
            Require(redirects);
        }

        void Require(GitConfigurationEntry entry) =>
            support.Require(GitFeature.TransferSetting, $"the configuration '{UntrustedText.Neutralize(entry.ToString())}'", Advice);
    }

    /// <summary>Finds the value that applies to a URL: that of the most precise section, and the last one if there are several.</summary>
    internal static GitConfigurationEntry? Find(GitConfiguration configuration, string name, Uri url, string? userName)
    {
        (GitConfigurationEntry Entry, (int Host, int Path, int User) Precision)? best = null;
        foreach (var entry in configuration.Entries)
        {
            const string Section = "http.";
            if (!entry.Key.StartsWith(Section, StringComparison.Ordinal) || !entry.Key.EndsWith("." + name, StringComparison.Ordinal))
            {
                continue;
            }

            var length = entry.Key.Length - Section.Length - name.Length - 1;
            if ((length < 0 ? (0, 0, 0) : Match(entry.Key.Substring(Section.Length, length), url, userName)) is { } precision
                && (best is null || precision.CompareTo(best.Value.Precision) >= 0))
            {
                best = (entry, precision);
            }
        }

        return best?.Entry;
    }

    /// <summary>Compares a URL with that of a section, whose host can contain "*" instead of a label.</summary>
    /// <returns>The precision of the section, or null if it does not concern the URL.</returns>
    private static (int Host, int Path, int User)? Match(string pattern, Uri url, string? userName)
    {
        const string Label = "any-label";
        var authority = pattern.IndexOf("://", StringComparison.Ordinal) + 3;
        if (authority < 3 || pattern.Contains(Label, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        // .NET does not accept "*" in a host.
        var end = pattern.IndexOf('/', authority);
        var host = end < 0 ? pattern[authority..] : pattern[authority..end];
        if (!Uri.TryCreate(pattern[..authority] + host.Replace("*", Label, StringComparison.Ordinal) + (end < 0 ? "" : pattern[end..]), UriKind.Absolute, out var expected)
            || expected.Scheme != url.Scheme
            || expected.Port != url.Port)
        {
            return null;
        }

        var (expectedLabels, labels) = (expected.IdnHost.Split('.'), url.IdnHost.Split('.'));
        if (expectedLabels.Length != labels.Length || !expectedLabels.Zip(labels).All(l => l.First == Label || l.First.Equals(l.Second, StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        var (expectedPath, path) = (expected.AbsolutePath.TrimEnd('/') + "/", url.AbsolutePath.TrimEnd('/') + "/");
        var expectedUser = expected.UserInfo.Split(':')[0];
        return path.StartsWith(expectedPath, StringComparison.Ordinal) && (expectedUser.Length == 0 || Uri.UnescapeDataString(expectedUser) == userName)
            ? (host.Length + 1, expectedPath.Length, expectedUser.Length)
            : null;
    }

    /// <summary>This setting is a Boolean or "initial".</summary>
    private static bool IsFalse(string? value) =>
        value != "initial" && ConfigurationValue.ParseBoolean(value) == false;
}
