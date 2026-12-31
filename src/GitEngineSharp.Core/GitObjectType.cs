namespace GitEngineSharp;

/// <summary>The type of a Git object. The values are those used in packs.</summary>
public enum GitObjectType
{
    /// <summary>No type. Never valid for an object.</summary>
    None = 0,

    /// <summary>A commit.</summary>
    Commit = 1,

    /// <summary>A directory.</summary>
    Tree = 2,

    /// <summary>The content of a file.</summary>
    Blob = 3,

    /// <summary>An annotated tag.</summary>
    Tag = 4,
}
