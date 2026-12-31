namespace GitEngineSharp;

/// <summary>Whether to look for files that moved. Git does not record it: it is deduced from the contents.</summary>
public enum GitRenameDetection
{
    /// <summary>Renames, like "git diff" by default: a file that was deleted and one that was added, with a similar content.</summary>
    Renames,

    /// <summary>
    /// Renames, and copies of files that were changed or deleted at the same time: "git diff -C". A copy of a file that did not change
    /// is not found, as with Git.
    /// </summary>
    RenamesAndCopies,

    /// <summary>Nothing: a renamed file is listed as deleted, and as added. No content is read.</summary>
    None,
}
