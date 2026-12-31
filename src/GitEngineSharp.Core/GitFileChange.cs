namespace GitEngineSharp;

/// <summary>A file that differs between two versions.</summary>
public sealed record GitFileChange
{
    internal GitFileChange(GitChangeKind kind, GitFileVersion? old, GitFileVersion? @new)
    {
        Kind = kind;
        Old = old;
        New = @new;
    }

    /// <summary>What happened to the file.</summary>
    public GitChangeKind Kind { get; }

    /// <summary>The file before the change, or null if it was added.</summary>
    public GitFileVersion? Old { get; }

    /// <summary>The file after the change, or null if it was deleted.</summary>
    public GitFileVersion? New { get; }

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
