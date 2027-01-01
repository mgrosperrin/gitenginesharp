namespace GitEngineSharp;

/// <summary>Why a merge needs a decision.</summary>
public enum GitTreeConflictKind
{
    /// <summary>
    /// Both sides changed the same lines of a file, the target of a symbolic link, or the permissions of a file in different ways. The file has
    /// conflict markers, or our version if this is not a text.
    /// </summary>
    Content,

    /// <summary>Both sides changed a file that cannot be merged line by line, because it is binary or exceeds 512 MB. It has our version.</summary>
    Binary,

    /// <summary>One side deleted a file that the other one changed. It has the changed version.</summary>
    ModifiedAndDeleted,

    /// <summary>One side deleted a file that the other one renamed. It is at its new path.</summary>
    RenamedAndDeleted,

    /// <summary>Both sides renamed the same file to different paths. It is at both of them.</summary>
    RenamedTwice,

    /// <summary>
    /// A file that a side renamed and that has conflicts in its content is also at the path of another file. Conflict markers can be inside others.
    /// </summary>
    RenamedToSamePath,

    /// <summary>A file has the path of a directory of the other side. The name of its side is added to its name.</summary>
    FileAndDirectory,

    /// <summary>
    /// The two sides have different things at the same path, such as a file and a symbolic link. The name of its side is added to the name of one
    /// of them, or of both.
    /// </summary>
    DifferentTypes,

    /// <summary>Both sides changed the commit of a submodule. Our commit is kept. The history of the submodule is not looked at.</summary>
    Submodule,

    /// <summary>
    /// A file was moved to the directory to which the other side renamed the one that contained it. Someone must confirm: see
    /// <see cref="GitTreeMergeOptions.DirectoryRenames"/>.
    /// </summary>
    DirectoryRenameToConfirm,

    /// <summary>A file did not follow its directory, that the other side renamed, because something else is already there.</summary>
    DirectoryRenameBlocked,

    /// <summary>Several files did not follow their directories, that the other side renamed, because they would all go to the same path.</summary>
    DirectoryRenameToSamePath,

    /// <summary>
    /// The other side moved the files of a directory to several ones, without a majority: it is not known where the new files of this directory
    /// should go. They stay where they are.
    /// </summary>
    DirectorySplit,
}
