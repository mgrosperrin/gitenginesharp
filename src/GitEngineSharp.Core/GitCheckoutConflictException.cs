namespace GitEngineSharp;

/// <summary>
/// A change of the working directory would lose something that is not in a commit. Nothing was changed: commit these files, move them or
/// restore them first.
/// </summary>
public sealed class GitCheckoutConflictException : GitException
{
    private const int MaxShownCount = 10;

    internal GitCheckoutConflictException(IReadOnlyList<GitPath> modified, IReadOnlyList<GitPath> untracked)
        : base(CreateMessage(modified, untracked)) => (ModifiedFiles, UntrackedFiles) = (modified, untracked);

    /// <summary>The files that have changes, staged or not, and that would be replaced or deleted. They are sorted.</summary>
    public IReadOnlyList<GitPath> ModifiedFiles { get; }

    /// <summary>
    /// The untracked files that are at the place of files to write or to delete. They are sorted. The path of a directory that contains
    /// another repository ends with "/".
    /// </summary>
    public IReadOnlyList<GitPath> UntrackedFiles { get; }

    private static string CreateMessage(IReadOnlyList<GitPath> modified, IReadOnlyList<GitPath> untracked)
    {
        var message = "Nothing was changed, because this would lose";
        message += modified.Count > 0 ? $" the changes of {Show(modified)}" : "";
        message += modified.Count > 0 && untracked.Count > 0 ? ", and" : "";
        message += untracked.Count > 0 ? $" the untracked files {Show(untracked)}" : "";
        return message + ".";
    }

    private static string Show(IReadOnlyList<GitPath> paths)
    {
        var shown = string.Join(", ", paths.Take(MaxShownCount).Select(p => $"'{UntrustedText.Neutralize(p.ToString())}'"));
        return paths.Count > MaxShownCount ? $"{shown} and {paths.Count - MaxShownCount} others" : shown;
    }
}
