namespace GitEngineSharp;

/// <summary>Which ignored files to list, like the option "--ignored" of "git status".</summary>
public enum GitIgnoredFilesMode
{
    /// <summary>None of them.</summary>
    None,

    /// <summary>
    /// The files, but only the name of a directory that contains nothing else, unless <see cref="GitUntrackedFilesMode.All"/> is chosen.
    /// </summary>
    Traditional,

    /// <summary>The files and the directories that a rule designates, but not what these directories contain.</summary>
    Matching,
}
