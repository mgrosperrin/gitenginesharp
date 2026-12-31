using System.Buffers;

namespace GitEngineSharp.References;

/// <summary>The names that Git accepts for a reference, as documented by "git check-ref-format".</summary>
internal static class ReferenceNameRules
{
    private static readonly SearchValues<byte> Forbidden = SearchValues.Create("~^:?*[\\\x7F"u8);

    /// <summary>The full name of a branch from its short name.</summary>
    /// <exception cref="ArgumentException">The name is not valid for a branch.</exception>
    public static GitPath GetBranchName(string name) => GetFullName(name, "refs/heads/", "branch");

    /// <summary>The full name of a tag from its short name.</summary>
    /// <exception cref="ArgumentException">The name is not valid for a tag.</exception>
    public static GitPath GetTagName(string name) => GetFullName(name, "refs/tags/", "tag");

    /// <summary>
    /// Checks the name of a branch or tag to create. Git refuses some valid names, which its commands would take for an option or for
    /// the current commit. They can exist nevertheless, so they are only refused here.
    /// </summary>
    /// <exception cref="ArgumentException">The name must not be used.</exception>
    public static void ThrowIfCreationRefused(GitPath fullName, string parameterName)
    {
        var name = fullName.Bytes[(fullName.Bytes[5..].IndexOf((byte)'/') + 6)..];
        if (name.StartsWith((byte)'-') || name.SequenceEqual("HEAD"u8))
        {
            throw new ArgumentException("A new branch or tag cannot be called \"HEAD\" or start with \"-\".", parameterName);
        }
    }

    /// <summary>Whether a full name, such as "refs/heads/main", is valid.</summary>
    public static bool IsValid(ReadOnlySpan<byte> name)
    {
        if (name.IndexOf((byte)'/') < 0
            || name[^1] == '.'
            || name.IndexOf(".."u8) >= 0
            || name.IndexOf("@{"u8) >= 0
            || name.ContainsAnyInRange((byte)0, (byte)' ')
            || name.ContainsAny(Forbidden))
        {
            return false;
        }

        foreach (var range in name.Split((byte)'/'))
        {
            var component = name[range];
            if (component.IsEmpty || component[0] == '.' || component.EndsWith(".lock"u8))
            {
                return false;
            }
        }

        return true;
    }

    private static GitPath GetFullName(string name, string prefix, string kind)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (name.StartsWith("refs/", StringComparison.Ordinal))
        {
            throw new ArgumentException($"The short name of the {kind} is expected, such as \"main\" or \"v1.0\".", nameof(name));
        }

        var fullName = new GitPath(prefix + name);
        return IsValid(fullName.Bytes)
            ? fullName
            : throw new ArgumentException($"The name is not valid for a {kind}.", nameof(name));
    }
}
