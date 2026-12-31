namespace GitEngineSharp;

/// <summary>What happened to a file between two versions.</summary>
public enum GitChangeKind
{
    /// <summary>The file exists only in the new version.</summary>
    Added,

    /// <summary>The file exists only in the old version.</summary>
    Deleted,

    /// <summary>The content of the file has changed, or whether it is executable.</summary>
    Modified,

    /// <summary>The path now designates something else: for example, a file became a symbolic link or a submodule.</summary>
    TypeChanged,

    /// <summary>The file moved, possibly with some changes. Its old path no longer designates it.</summary>
    Renamed,

    /// <summary>The file is new, and its content comes from another one, possibly with some changes.</summary>
    Copied,
}
