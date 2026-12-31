using GitEngineSharp.Repositories;

namespace GitEngineSharp.References;

/// <summary>
/// The references of a repository on the disk: each has a file, or a line in the file "packed-refs", or both, in which case the file takes
/// precedence. Git can move them from one to the other at any time.
/// </summary>
internal sealed class DiskReferenceStore : IReferenceStore
{
    private readonly DiskRepository _repository;
    private readonly LooseReferences _loose;

    /// <exception cref="GitFeatureNotSupportedException">The references are stored in another format.</exception>
    public DiskReferenceStore(DiskRepository repository)
    {
        RepositoryFormat.ThrowIfReftable(repository.Location, repository.Format);
        _repository = repository;
        _loose = new LooseReferences(repository.Location, repository.Format.HashAlgorithm);
        Packed = new PackedReferenceFile(repository.Location, repository.Format.HashAlgorithm);
        Reflog = new Reflog(repository.Configuration, repository.SharedPermissions, repository.Format.HashAlgorithm, repository.WorkTree is null);
    }

    public PackedReferenceFile Packed { get; }

    public Reflog Reflog { get; }

    /// <inheritdoc/>
    public GitReference? Find(GitPath name) =>
        Read(name) is { } value ? new GitReference(name, value.Resolve(Read), value.Target) : null;

    /// <inheritdoc/>
    public IReadOnlyList<GitReference> List(GitPath prefix)
    {
        // In this order, a reference that Git packs in the meantime is seen at least once.
        var loose = _loose.List(prefix);
        var result = new List<GitReference>();
        if ("HEAD"u8.StartsWith(prefix.Bytes) && Find("HEAD") is { } head)
        {
            result.Add(head);
        }

        var next = 0;
        foreach (var (name, id) in Packed.Read().List(prefix))
        {
            for (; next < loose.Count && loose[next].Name <= name; next++)
            {
                AddLoose();
            }

            if (next == 0 || loose[next - 1].Name != name)
            {
                result.Add(new GitReference(name, id, null));
            }
        }

        for (; next < loose.Count; next++)
        {
            AddLoose();
        }

        return result;

        void AddLoose()
        {
            var (name, value) = loose[next];
            result.Add(new GitReference(name, value.Resolve(Read), value.Target));
        }
    }

    /// <summary>Reads a reference, without following it if it is symbolic.</summary>
    /// <returns>The content, or null if the reference does not exist.</returns>
    /// <exception cref="GitException">The reference is invalid.</exception>
    public ReferenceValue? Read(GitPath name)
    {
        if (ReferenceFile.Find(_repository.Location, name) is not { } file)
        {
            return null;
        }

        // A reference can leave the file "packed-refs" if it is deleted then created again after the first look.
        return _loose.Read(file)
            ?? (Packed.Read().Find(name) is { } id ? ReferenceValue.To(id) : _loose.Read(file));
    }

    /// <summary>Reads the log of a reference, the most recent entry first. It is empty if there is none.</summary>
    /// <exception cref="GitException">The log is invalid. This can happen during the enumeration.</exception>
    public IEnumerable<ReflogEntry> ReadLog(GitPath name) =>
        ReferenceFile.Find(_repository.Location, name) is { CanExist: true } file ? Reflog.Read(file) : [];

    /// <summary>Changes references. Everything is checked and locked before the first one is changed.</summary>
    /// <exception cref="ArgumentException">A name, an ID or a message is invalid.</exception>
    /// <exception cref="ReferenceChangedException">A reference does not contain what was expected. Nothing was changed.</exception>
    /// <exception cref="GitLockedException">Another program is changing the same references. Nothing was changed.</exception>
    /// <exception cref="GitException">A name conflicts with another one, or a reference is invalid. Nothing was changed.</exception>
    /// <exception cref="IOException">
    /// A file cannot be written. As in Git, if this only happens once everything was checked, some references can already be changed.
    /// </exception>
    /// <exception cref="UnauthorizedAccessException">A file cannot be written, with the same consequences.</exception>
    public void Update(IReadOnlyCollection<ReferenceUpdate> updates, CancellationToken cancellationToken = default)
    {
        using var transaction = new ReferenceTransaction(_repository, this);
        transaction.Prepare(updates, cancellationToken);
        transaction.Commit();
    }
}
