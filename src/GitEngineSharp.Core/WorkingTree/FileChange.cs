using GitEngineSharp.Staging;

namespace GitEngineSharp.WorkingTree;

/// <summary>What the working tree has at the path of an entry of the index.</summary>
/// <param name="Status">The difference with the entry.</param>
/// <param name="Mode">What there is, or <see cref="GitFileMode.None"/>.</param>
internal readonly record struct FileChange(GitFileStatus Status, GitFileMode Mode)
{
    /// <summary>
    /// The new properties of the file, if its content had to be read and has not changed. The index can record them. Null if a filter was
    /// ignored: Git must still be able to see what it would change.
    /// </summary>
    public FileStamp? VerifiedStamp { get; init; }
}
