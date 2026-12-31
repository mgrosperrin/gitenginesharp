using System.Collections;

namespace GitEngineSharp;

/// <summary>The files that differ between two versions, in the order of the paths. A renamed file is at the place of its new path.</summary>
public sealed class GitFileChanges : IReadOnlyList<GitFileChange>
{
    private readonly IReadOnlyList<GitFileChange> _changes;

    internal GitFileChanges(IReadOnlyList<GitFileChange> changes, bool isRenameDetectionLimited)
    {
        _changes = changes;
        IsRenameDetectionLimited = isRenameDetectionLimited;
    }

    /// <summary>
    /// Whether some files were not compared, because there were too many of them, as in Git (see <see cref="GitDiffOptions.RenameLimit"/>),
    /// or because they exceed 512 MB, a limit that Git does not have. Renames and copies with a changed content may then be listed as
    /// additions and deletions.
    /// </summary>
    public bool IsRenameDetectionLimited { get; }

    /// <inheritdoc/>
    public int Count => _changes.Count;

    /// <inheritdoc/>
    public GitFileChange this[int index] => _changes[index];

    /// <inheritdoc/>
    public IEnumerator<GitFileChange> GetEnumerator() => _changes.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
