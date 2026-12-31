using GitEngineSharp.Files;

namespace GitEngineSharp.Staging;

/// <summary>The index while no other program can change it. Without <see cref="Commit"/>, the file is left as it is.</summary>
internal sealed class LockedIndex : IDisposable
{
    private readonly LockFile _file;
    private readonly StagingIndex _original;
    private readonly IndexSettings _settings;

    /// <param name="file">The lock, which this object releases.</param>
    /// <param name="index">The content, read after the lock was taken.</param>
    /// <param name="settings">How to write the file.</param>
    public LockedIndex(LockFile file, StagingIndex index, IndexSettings settings)
    {
        _file = file;
        _original = index;
        _settings = settings;
        Index = index;
    }

    /// <summary>The content to change or to replace. A new one can contain entries of the previous one, as they are.</summary>
    public StagingIndex Index { get; set; }

    /// <summary>Whether the file was the same when another index was read.</summary>
    public bool IsSameAs(StagingIndex earlier) => _original.Fingerprint.HasSameContent(earlier.Fingerprint);

    /// <summary>Writes the content if it has changed, and unlocks the index.</summary>
    /// <exception cref="GitInvalidDataException">An entry has no ID.</exception>
    public void Commit(CancellationToken cancellationToken)
    {
        if (ReferenceEquals(Index, _original) && !Index.IsChanged)
        {
            _file.Dispose();
            return;
        }

        Index.ForgetRacySizes(_original.Fingerprint);
        var version = Index.Version ?? _original.Version ?? _settings.Version;
        IndexWriter.Write(_file.Content, Index, version, _settings.SkipsHash, cancellationToken);
        _settings.Permissions?.Apply(_file.Content.Name);
        if (_settings.IsHardened)
        {
            _file.Content.Flush(flushToDisk: true);
        }

        _file.Commit();
    }

    public void Dispose() => _file.Dispose();
}
