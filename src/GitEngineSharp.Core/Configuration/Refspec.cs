using GitEngineSharp.References;

namespace GitEngineSharp.Configuration;

/// <summary>
/// A rule that says under which local name to store the references of a server, such as "+refs/heads/*:refs/remotes/origin/*" in
/// "remote.origin.fetch". Each side can contain one "*".
/// </summary>
internal sealed class Refspec
{
    private Refspec(GitPath source, GitPath? destination, bool isForced, bool isNegative)
    {
        Source = source;
        Destination = destination;
        IsForced = isForced;
        IsNegative = isNegative;
        IsPattern = source.Bytes.Contains((byte)'*');
    }

    /// <summary>The name on the server. If it is not complete, see <see cref="GetSourceNames"/>.</summary>
    public GitPath Source { get; }

    /// <summary>The complete local name, or null if the reference is not stored.</summary>
    public GitPath? Destination { get; }

    /// <summary>Whether the new value can lose commits of the old one.</summary>
    public bool IsForced { get; }

    /// <summary>Whether the references are those to leave out, instead of those to retrieve.</summary>
    public bool IsNegative { get; }

    public bool IsPattern { get; }

    /// <summary>Reads a rule for a fetch.</summary>
    /// <exception cref="GitInvalidDataException">The rule is invalid.</exception>
    /// <exception cref="GitFeatureNotSupportedException">The rule designates an object by its ID.</exception>
    public static Refspec Parse(string text)
    {
        var isForced = text.StartsWith('+');
        var isNegative = text.StartsWith('^');
        var (rule, separator, source) = Split(text);
        var destination = separator < 0 || separator == rule.Length - 1 ? null : rule[(separator + 1)..];
        if (source is "" or "@")
        {
            source = isNegative ? "" : "HEAD";
        }

        if (DesignatesObject(text))
        {
            throw new GitFeatureNotSupportedException(
                GitFeature.TransferSetting, $"the rule '{UntrustedText.Neutralize(text)}', which designates an object by its ID", "Use the name of a reference.");
        }

        var isPattern = source.Contains('*', StringComparison.Ordinal);
        var isValid = IsValid(source)
            && (isNegative ? separator < 0 : destination is null ? !isPattern : IsValid(destination) && isPattern == destination.Contains('*', StringComparison.Ordinal));
        return isValid
            ? new Refspec(source, destination is null ? default(GitPath?) : Complete(destination), isForced, isNegative)
            : throw new GitInvalidDataException($"The rule '{UntrustedText.Neutralize(text)}' of a remote is invalid.");
    }

    /// <summary>Whether a rule designates an object by its ID instead of a reference, which is not supported.</summary>
    public static bool DesignatesObject(string text) => ObjectId.TryParse(Split(text).Source, out _);

    /// <summary>The complete names that a short name can designate on a server, the first ones being preferred.</summary>
    public static IEnumerable<GitPath> GetFullNames(GitPath name)
    {
        var text = name.ToString();
        return [name, $"refs/{text}", $"refs/tags/{text}", $"refs/heads/{text}", $"refs/remotes/{text}", $"refs/remotes/{text}/HEAD"];
    }

    /// <summary>The complete names that the source can designate, if it is not a pattern.</summary>
    public IEnumerable<GitPath> GetSourceNames() => GetFullNames(Source);

    /// <summary>Whether the source designates a reference of the server.</summary>
    /// <param name="name">The complete name.</param>
    public bool Matches(GitPath name) => Match(Source, name) is not null;

    /// <summary>The local name of a reference of the server, or null if the rule does not store it.</summary>
    /// <param name="name">The complete name.</param>
    public GitPath? GetDestination(GitPath name) => Destination is { } destination ? Convert(name, Source, destination) : null;

    /// <summary>The name on the server of a local reference, or null if the rule does not store anything there.</summary>
    /// <param name="name">The complete name.</param>
    public GitPath? GetSource(GitPath name) => Destination is { } destination ? Convert(name, destination, Source) : null;

    private static (string Rule, int Separator, string Source) Split(string text)
    {
        var rule = text.StartsWith('+') || text.StartsWith('^') ? text[1..] : text;
        var separator = rule.LastIndexOf(':');
        return (rule, separator, separator < 0 ? rule : rule[..separator]);
    }

    private static bool IsValid(string name)
    {
        var first = name.IndexOf('*', StringComparison.Ordinal);
        if (first != name.LastIndexOf('*'))
        {
            return false;
        }

        // A prefix allows names of a single level, such as "HEAD" or "main".
        return name.Length > 0 && ReferenceNameRules.IsValid(new GitPath("refs/" + name.Replace('*', 'x')).Bytes);
    }

    private static string Complete(string destination) =>
        destination.StartsWith("refs/", StringComparison.Ordinal) ? destination
        : destination.StartsWith("heads/", StringComparison.Ordinal)
            || destination.StartsWith("tags/", StringComparison.Ordinal)
            || destination.StartsWith("remotes/", StringComparison.Ordinal) ? "refs/" + destination
        : "refs/heads/" + destination;

    private static GitPath? Convert(GitPath name, GitPath from, GitPath to)
    {
        if (Match(from, name) is not { } match)
        {
            return null;
        }

        var star = to.Bytes.IndexOf((byte)'*');
        return star < 0 ? to : new GitPath((byte[])[.. to.Bytes[..star], .. match.Bytes, .. to.Bytes[(star + 1)..]]);
    }

    /// <summary>Gives what the "*" of a pattern stands for in a name, or null if the name does not match.</summary>
    private static GitPath? Match(GitPath pattern, GitPath name)
    {
        var star = pattern.Bytes.IndexOf((byte)'*');
        if (star < 0)
        {
            return pattern == name ? new GitPath("") : default(GitPath?);
        }

        var start = pattern.Bytes[..star];
        var end = pattern.Bytes[(star + 1)..];
        return name.Bytes.Length >= start.Length + end.Length && name.Bytes.StartsWith(start) && name.Bytes.EndsWith(end)
            ? new GitPath(name.Memory[star..^end.Length])
            : default(GitPath?);
    }
}
