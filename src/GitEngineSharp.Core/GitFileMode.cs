namespace GitEngineSharp;

/// <summary>What an entry of a tree is. The values are the Unix modes that Git stores.</summary>
public enum GitFileMode
{
    /// <summary>No mode. Never valid for an entry.</summary>
    None = 0,

    /// <summary>A directory: 040000.</summary>
    Directory = 0x4000,

    /// <summary>A regular file: 100644.</summary>
    File = 0x81A4,

    /// <summary>An executable file: 100755.</summary>
    Executable = 0x81ED,

    /// <summary>A symbolic link, whose blob contains the target: 120000.</summary>
    SymbolicLink = 0xA000,

    /// <summary>A commit of a submodule: 160000.</summary>
    Submodule = 0xE000,
}
