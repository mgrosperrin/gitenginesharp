namespace GitEngineSharp;

/// <summary>Which untracked files to list, like the option "--untracked-files" of "git status".</summary>
public enum GitUntrackedFilesMode
{
    /// <summary>None of them. This avoids reading all the directories.</summary>
    None,

    /// <summary>The files, but only the name of a directory that contains no tracked file.</summary>
    Normal,

    /// <summary>All the files.</summary>
    All,
}
