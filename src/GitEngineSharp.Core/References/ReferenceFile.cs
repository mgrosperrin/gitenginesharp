using System.Text;
using GitEngineSharp.Objects;
using GitEngineSharp.Repositories;

namespace GitEngineSharp.References;

/// <summary>Where the file and the log of a reference are. Each worktree has its own "HEAD" and some other references.</summary>
/// <param name="Directory">The directory of the repository, or that of a worktree in the repository.</param>
/// <param name="Name">The name of the reference in this directory.</param>
internal sealed record ReferenceFile(string Directory, string Name)
{
    private const string MainWorktree = "main-worktree/";
    private const string Worktrees = "worktrees/";

    private static readonly string[] WindowsDevices = ["CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$"];

    /// <summary>The start of the names of the references that each worktree has for itself, besides those outside "refs/".</summary>
    public static IReadOnlyList<string> WorktreePrefixes { get; } = ["refs/bisect/", "refs/worktree/", "refs/rewritten/"];

    public string Path => System.IO.Path.Join(Directory, Name);

    public string LogPath => System.IO.Path.Join(Directory, "logs", Name);

    /// <summary>The number of directories to remove when they are empty: all of them, except "refs/heads" and the like.</summary>
    public int RemovableParentCount => Math.Max(0, Name.Count(c => c == '/') - 2);

    /// <summary>Whether Windows would accept this file. Otherwise, the reference can only be packed.</summary>
    public bool CanExist => !OperatingSystem.IsWindows() || Name.Split('/').All(IsPossibleOnWindows);

    /// <summary>Finds the file of a reference from its full name.</summary>
    /// <returns>The file, which may not exist, or null if this is not the name of a reference.</returns>
    /// <exception cref="GitException">The name is not valid UTF-8, which .NET cannot use for a file.</exception>
    public static ReferenceFile? Find(RepositoryLocation location, GitPath name)
    {
        var isPerWorktree = IsPerWorktree(name.Bytes);
        if (!isPerWorktree && !ReferenceNameRules.IsValid(name.Bytes))
        {
            return null;
        }

        string text;
        try
        {
            text = GitText.StrictUtf8.GetString(name.Bytes);
        }
        catch (DecoderFallbackException e)
        {
            throw new GitException(
                $"The name of the reference '{UntrustedText.Neutralize(name.ToString())}' is not valid UTF-8, which is not supported.", e);
        }

        if (isPerWorktree)
        {
            return new ReferenceFile(location.GitDirectory, text);
        }

        if (text.StartsWith("refs/", StringComparison.Ordinal))
        {
            return new ReferenceFile(location.CommonDirectory, text);
        }

        if (text.StartsWith(MainWorktree, StringComparison.Ordinal))
        {
            return IsPerWorktree(name.Bytes[MainWorktree.Length..]) ? new ReferenceFile(location.CommonDirectory, text[MainWorktree.Length..]) : null;
        }

        var end = text.StartsWith(Worktrees, StringComparison.Ordinal) ? text.IndexOf('/', Worktrees.Length) : -1;
        return end >= 0 && IsPerWorktree(Encoding.UTF8.GetBytes(text[(end + 1)..]))
            ? new ReferenceFile(System.IO.Path.Join(location.CommonDirectory, text[..end]), text[(end + 1)..])
            : null;
    }

    public static bool IsPossibleOnWindows(string component)
    {
        var name = component.Split('.')[0];
        return !component.EndsWith('.')
            && !component.AsSpan().ContainsAny("<>\"|")
            && !WindowsDevices.Contains(name, StringComparer.OrdinalIgnoreCase)
            && !(name.Length == 4
                && (name.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || name.StartsWith("LPT", StringComparison.OrdinalIgnoreCase))
                && "0123456789\u00B9\u00B2\u00B3".Contains(name[3], StringComparison.Ordinal));
    }

    private static bool IsPerWorktree(ReadOnlySpan<byte> name)
    {
        if (ReferenceNameRules.IsRootName(name))
        {
            return true;
        }

        foreach (var prefix in WorktreePrefixes)
        {
            if (name.Length > prefix.Length && Ascii.Equals(name[..prefix.Length], prefix))
            {
                return ReferenceNameRules.IsValid(name);
            }
        }

        return false;
    }
}
