namespace GitEngineSharp.Configuration;

/// <summary>Gives the URLs that Git would use for a remote, once its rewriting rules are applied.</summary>
internal static class RemoteUrls
{
    private const string UrlPrefix = "url.";

    /// <summary>The URLs of a remote for a fetch. Git uses only the first one.</summary>
    public static IReadOnlyList<string> GetFetchUrls(GitConfiguration configuration, string remote)
    {
        var rules = GetRules(configuration, "insteadof");
        return [.. GetList(configuration, remote, "url").Select(url => Rewrite(url, rules) ?? url)];
    }

    /// <summary>The URLs of a remote for a push. Git pushes to all of them.</summary>
    public static IReadOnlyList<string> GetPushUrls(GitConfiguration configuration, string remote)
    {
        var rules = GetRules(configuration, "insteadof");
        if (GetList(configuration, remote, "pushurl") is { Count: > 0 } explicitUrls)
        {
            // The rules for pushes do not apply to URLs that are already for pushes.
            return [.. explicitUrls.Select(url => Rewrite(url, rules) ?? url)];
        }

        // If a rule for pushes applies to some of the URLs, Git no longer pushes to the others.
        var pushRules = GetRules(configuration, "pushinsteadof");
        var rewritten = GetList(configuration, remote, "url").Select(url => Rewrite(url, pushRules)).OfType<string>().ToList();
        return rewritten.Count > 0 ? rewritten : GetFetchUrls(configuration, remote);
    }

    /// <summary>Whether Git would replace a URL that is given to it directly, instead of the name of a remote.</summary>
    public static bool IsRewritten(GitConfiguration configuration, string url, bool isPush)
    {
        var rewritten = isPush ? Rewrite(url, GetRules(configuration, "pushinsteadof")) : null;
        return (rewritten ?? Rewrite(url, GetRules(configuration, "insteadof")) ?? url) != url;
    }

    private static List<string> GetList(GitConfiguration configuration, string remote, string name)
    {
        var values = new List<string>();
        foreach (var entry in configuration.Entries.Where(e => e.Key == $"remote.{remote}.{name}"))
        {
            // An empty value removes those of the previous levels.
            if (entry.Value is { Length: 0 })
            {
                values.Clear();
                continue;
            }

            values.Add(entry.Value ?? throw new GitInvalidDataException($"The configuration key {UntrustedText.Neutralize(entry.ToString())} has no value."));
        }

        return values;
    }

    /// <summary>Gives the start of the URLs to rewrite, with its replacement.</summary>
    private static List<(string Start, string Replacement)> GetRules(GitConfiguration configuration, string name)
    {
        var suffix = $".{name}";
        return configuration.Entries
            .Where(e => e.Key.StartsWith(UrlPrefix, StringComparison.Ordinal)
                && e.Key.EndsWith(suffix, StringComparison.Ordinal)
                && e.Key.Length >= UrlPrefix.Length + suffix.Length)
            .Select(e => (
                e.Value ?? throw new GitInvalidDataException($"The configuration key {UntrustedText.Neutralize(e.ToString())} has no value."),
                e.Key[UrlPrefix.Length..^suffix.Length]))
            .GroupBy(r => r.Item2, StringComparer.Ordinal)
            .SelectMany(g => g)
            .ToList();
    }

    /// <summary>Applies the longest rule, the first one if there are several. Returns null if none applies.</summary>
    private static string? Rewrite(string url, List<(string Start, string Replacement)> rules)
    {
        (string Start, string Replacement)? best = null;
        foreach (var rule in rules)
        {
            if (url.StartsWith(rule.Start, StringComparison.Ordinal) && (best is null || rule.Start.Length > best.Value.Start.Length))
            {
                best = rule;
            }
        }

        return best is { } applied ? applied.Replacement + url[applied.Start.Length..] : null;
    }
}
