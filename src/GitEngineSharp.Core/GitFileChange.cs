namespace GitEngineSharp;

/// <summary>A file that differs between two versions.</summary>
public sealed record GitFileChange
{
    internal GitFileChange(GitChangeKind kind, GitFileVersion? old, GitFileVersion? @new, int? similarity = null)
    {
        Kind = kind;
        Old = old;
        New = @new;
        Similarity = similarity;
    }

    /// <summary>What happened to the file.</summary>
    public GitChangeKind Kind { get; }

    /// <summary>
    /// The file before the change, or null if it was added. The path is different from that of <see cref="New"/> only for a renamed or
    /// copied file.
    /// </summary>
    public GitFileVersion? Old { get; }

    /// <summary>The file after the change, or null if it was deleted.</summary>
    public GitFileVersion? New { get; }

    /// <summary>
    /// For a renamed or copied file, how much of the content was kept, from 0 to 100 percent. As in Git, a file with the same lines in
    /// another order also has 100.
    /// </summary>
    public int? Similarity { get; }

    /// <summary>The path of the file: the new one, or the old one if the file was deleted.</summary>
    public GitPath Path => (New ?? Old)!.Value.Path;

    /// <summary>Describes the change of a path from what is there before and after. At least one of them exists.</summary>
    internal static GitFileChange Create(GitFileVersion? old, GitFileVersion? @new)
    {
        var kind = (old, @new) switch
        {
            (null, _) => GitChangeKind.Added,
            (_, null) => GitChangeKind.Deleted,
            ({ } x, { } y) when x.Mode == y.Mode || (IsRegular(x.Mode) && IsRegular(y.Mode)) => GitChangeKind.Modified,
            _ => GitChangeKind.TypeChanged,
        };
        return new GitFileChange(kind, old, @new);
    }

    private static bool IsRegular(GitFileMode mode) => mode is GitFileMode.File or GitFileMode.Executable;
}
