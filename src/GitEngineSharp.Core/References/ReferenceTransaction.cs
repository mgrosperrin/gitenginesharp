using GitEngineSharp.Files;
using GitEngineSharp.Repositories;

namespace GitEngineSharp.References;

/// <summary>
/// Changes several references like Git: <see cref="Prepare"/> locks them and checks everything, then <see cref="Commit"/> applies the
/// changes. The locks are released at the end in any case.
/// </summary>
internal sealed class ReferenceTransaction(DiskRepository repository, DiskReferenceStore store) : IDisposable
{
    private const string Head = "HEAD";
    private const int DefaultReferenceTimeout = 100;
    private const int DefaultPackedTimeout = 1000;
    private const int MaxAttempts = 10;

    private readonly List<Change> _changes = [];
    private readonly HashSet<GitPath> _names = [];

    /// <summary>The directories that the names imply, such as "refs/heads/a" for "refs/heads/a/b".</summary>
    private readonly HashSet<GitPath> _directories = [];

    private readonly long _timeout = repository.Configuration.GetInteger("core.filesRefLockTimeout") ?? DefaultReferenceTimeout;
    private readonly bool _isHardened = HardeningSettings.Read(repository.Configuration).IncludesReferences;
    private readonly GitPath? _branch = store.Read(Head)?.Target;
    private GitIdentity? _committer;
    private LockFile? _packedLock;
    private string? _newPackedPath;

    /// <summary>Locks the references and checks that all the changes are possible.</summary>
    public void Prepare(IReadOnlyCollection<ReferenceUpdate> updates, CancellationToken cancellationToken)
    {
        foreach (var update in updates)
        {
            Add(Create(update));
        }

        // Others are added during the loop.
        for (var i = 0; i < _changes.Count; i++)
        {
            PrepareChange(_changes[i], cancellationToken);
        }

        PreparePackedReferences(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>Applies the changes.</summary>
    public void Commit()
    {
        // A new symbolic reference can designate a branch that is created at the same time.
        foreach (var change in _changes.Where(c => !c.IsDeletion).OrderBy(c => c.NewValue?.Target is not null))
        {
            Apply(change);
        }

        // If this is interrupted, a reference without a log is better than a log without a reference.
        var deletions = _changes.Where(c => c.IsDeletion).ToList();
        foreach (var deletion in deletions)
        {
            Reflog.Delete(deletion.File);
        }

        // Git must not pack these references before their files are deleted: "packed-refs" stays locked.
        if (_newPackedPath is { } path)
        {
            FileRetry.Run(() => File.Move(path, store.Packed.GetPath(), overwrite: true));
            _newPackedPath = null;
        }

        foreach (var deletion in deletions.Where(d => !Directory.Exists(d.File.Path)))
        {
            FileRetry.Run(() => File.Delete(deletion.File.Path));
        }
    }

    /// <summary>Releases the locks, and abandons what was not applied.</summary>
    public void Dispose()
    {
        if (_newPackedPath is not null)
        {
            File.Delete(_newPackedPath);
        }

        foreach (var change in _changes)
        {
            if (change.Lock is not null)
            {
                change.Lock.Dispose();
                if (!change.IsWritten)
                {
                    EmptyDirectories.RemoveParents(change.File.Path, change.File.RemovableParentCount);
                }
            }
        }

        _packedLock?.Dispose();
    }

    private static string Show(GitPath name) => UntrustedText.Neutralize(name.ToString());

    /// <summary>"refs" and "refs/heads" for "refs/heads/main".</summary>
    private static IEnumerable<GitPath> GetDirectories(GitPath name)
    {
        for (var i = 0; i < name.Bytes.Length; i++)
        {
            if (name.Bytes[i] == '/')
            {
                yield return new GitPath(name.Memory[..i]);
            }
        }
    }

    private Change Create(ReferenceUpdate update)
    {
        var file = GetFile(update.Name);
        if (update.NewValue is { } value)
        {
            if (value.Id is { } id && (id.IsNull || id.Algorithm != repository.Format.HashAlgorithm))
            {
                throw new ArgumentException("A new ID is null or belongs to another hash algorithm.", nameof(update));
            }

            if (value.Target is { } target
                && (ReferenceFile.Find(repository.Location, target) is null || (file.Name == Head && !target.Bytes.StartsWith("refs/"u8))))
            {
                throw new ArgumentException("The target of a symbolic reference is not the name of a reference.", nameof(update));
            }
        }

        if (file.Name is "FETCH_HEAD" or "MERGE_HEAD")
        {
            throw new ArgumentException($"'{Show(update.Name)}' is not a reference: it can contain several IDs.", nameof(update));
        }

        return new Change(update.Name, file, update.NewValue, update.Message is null ? null : Reflog.FormatMessage(update.Message))
        {
            Expected = update.Expected,
            FollowsSymbolic = update.FollowsSymbolic && update.NewValue?.Target is null,
        };
    }

    private ReferenceFile GetFile(GitPath name)
    {
        var file = ReferenceFile.Find(repository.Location, name)
            ?? throw new ArgumentException($"'{Show(name)}' is not a valid name for a reference.", nameof(name));
        if (!Directory.Exists(file.Directory))
        {
            throw new GitException($"The worktree of the reference '{Show(name)}' does not exist.");
        }

        return file.CanExist ? file : throw new GitException($"Windows does not allow a file with the name of the reference '{Show(name)}'.");
    }

    private void Add(Change change)
    {
        if (!_names.Add(change.Name))
        {
            throw new GitException($"The reference '{Show(change.Name)}' would be changed twice, perhaps through a symbolic reference.");
        }

        _directories.UnionWith(GetDirectories(change.Name));
        _changes.Add(change);
    }

    private void PrepareChange(Change change, CancellationToken cancellationToken)
    {
        change.Lock = Lock(change, cancellationToken);
        if (change.Referent is not null)
        {
            // This is "HEAD", whose log also contains the moves of its branch.
            PrepareLog(change);
            return;
        }

        var isSymbolicUpdate = change.NewValue?.Target is not null;
        if (change.Name == _branch && !isSymbolicUpdate && change.Through?.File != GetFile(Head))
        {
            Add(new Change(Head, GetFile(Head), null, change.Message) { Referent = change });
        }

        var value = store.Read(change.Name);
        if (change.Expected?.Target is { } expectedTarget && value?.Target != expectedTarget)
        {
            throw new ReferenceChangedException($"The reference '{Show(change.Name)}' does not designate '{Show(expectedTarget)}'.");
        }

        if (value?.Target is { } target && change.FollowsSymbolic)
        {
            if (change.Depth == ReferenceValue.MaxDepth)
            {
                throw new GitInvalidDataException("Symbolic references form a chain that is too long.");
            }

            change.Referent = new Change(target, GetFile(target), change.NewValue, change.Message)
            {
                Expected = change.Expected?.Id is null ? null : change.Expected,
                FollowsSymbolic = true,
                Through = change,
                Depth = change.Depth + 1,
            };
            Add(change.Referent);
            PrepareLog(change);
            return;
        }

        // Only known now: a deletion through "HEAD" concerns its branch, unless it is detached.
        if (change.IsDeletion && change.File.Name == Head)
        {
            throw new GitException($"'{Show(change.Name)}' cannot be deleted: a repository or a worktree cannot exist without \"HEAD\".");
        }

        change.OldId = value?.Resolve(store.Read);
        if (change.Expected?.Id is { } expected && (change.OldId ?? ObjectId.Null(expected.Algorithm)) != expected)
        {
            throw new ReferenceChangedException($"The reference '{Show(change.Name)}' designates {change.OldId?.ToString() ?? "nothing"} instead of {expected}.");
        }

        // As in Git, "HEAD" can move from a branch to the same one: only its log changes.
        var isLogged = isSymbolicUpdate && change.Message is not null;
        if (change.IsDeletion || (value == change.NewValue && !isLogged))
        {
            return;
        }

        if (value is null)
        {
            CheckAvailable(change);
        }

        if (Directory.Exists(change.File.Path) && !EmptyDirectories.Remove(change.File.Path))
        {
            throw new GitException($"The reference '{Show(change.Name)}' cannot be written: there are files in the directory of the same name.");
        }

        WriteLock(change);
        if (!isSymbolicUpdate || isLogged)
        {
            PrepareLog(change);
        }
    }

    private LockFile Lock(Change change, CancellationToken cancellationToken)
    {
        var path = change.File.Path;
        var directory = Path.GetDirectoryName(path)!;
        try
        {
            return EmptyDirectories.CreateFile(directory, repository.SharedPermissions, () => LockFile.Wait(path, _timeout, cancellationToken));
        }
        catch (IOException) when (FindParentFile(directory, change.File.Directory) is { } parent)
        {
            throw new GitException(
                $"The reference '{Show(change.Name)}' cannot be created or changed: '{UntrustedText.Neutralize(parent)}' is a file, not a directory.");
        }
    }

    private static string? FindParentFile(string directory, string root)
    {
        for (var current = directory; current.Length > root.Length; current = Path.GetDirectoryName(current)!)
        {
            if (File.Exists(current))
            {
                return current;
            }
        }

        return null;
    }

    /// <summary>Checks that no other reference prevents this one from being created, since a name cannot also be a directory.</summary>
    private void CheckAvailable(Change change)
    {
        var packed = store.Packed.Read();
        foreach (var directory in GetDirectories(change.Name))
        {
            if (_names.Contains(directory) || packed.Find(directory) is not null)
            {
                throw new GitException($"The reference '{Show(change.Name)}' cannot be created: '{Show(directory)}' exists.");
            }
        }

        if (_directories.Contains(change.Name) || packed.HasDirectory(change.Name))
        {
            throw new GitException($"The reference '{Show(change.Name)}' cannot be created: there are others in the directory '{Show(change.Name)}/'.");
        }
    }

    private void WriteLock(Change change)
    {
        var value = change.NewValue!.Value;
        var content = change.Lock!.Content;
        if (value.Target is { } target)
        {
            content.Write("ref: "u8);
            content.Write(target.Bytes);
        }
        else
        {
            Span<byte> hex = stackalloc byte[2 * ObjectId.MaxByteLength];
            hex = hex[..(2 * value.Id!.Value.ByteLength)];
            value.Id.Value.CopyHexTo(hex);
            content.Write(hex);
        }

        content.Write("\n"u8);
        content.Flush(_isHardened);
        content.Dispose();
        repository.SharedPermissions?.Apply(change.File.Path + ".lock");
        change.NeedsWrite = true;
    }

    private void PrepareLog(Change change)
    {
        change.IsLogged = store.Reflog.IsLogged(change.Name, change.File);
        if (change.IsLogged)
        {
            _committer ??= repository.Identities.GetCommitter(isStrict: false);
        }
    }

    /// <summary>Prepares a copy of "packed-refs" without the deleted references.</summary>
    private void PreparePackedReferences(CancellationToken cancellationToken)
    {
        var deleted = _changes.Where(c => c.IsDeletion).Select(c => c.Name).ToList();
        if (deleted.Count == 0)
        {
            return;
        }

        // Even if there is nothing to remove from it, Git must not pack the references during their deletion.
        var path = store.Packed.GetPath();
        var timeout = repository.Configuration.GetInteger("core.packedRefsTimeout") ?? DefaultPackedTimeout;
        _packedLock = LockFile.Wait(path, timeout, cancellationToken);
        _packedLock.Content.Dispose();
        var packed = store.Packed.Read(usesCache: false);
        if (!deleted.Exists(n => packed.Find(n) is not null))
        {
            return;
        }

        // Same name as Git. If it exists, it was left by an interrupted program, since the lock is held.
        var newPath = path + ".new";
        File.Delete(newPath);
        _newPackedPath = newPath;
        using (var file = new FileStream(newPath, FileMode.CreateNew, FileAccess.Write))
        {
            packed.WriteWithout(deleted, file);
            file.Flush(_isHardened);
        }

        repository.SharedPermissions?.Apply(newPath);
    }

    private void Apply(Change change)
    {
        if (change.IsLogged)
        {
            var origin = change;
            while (origin.Referent is { } referent)
            {
                origin = referent;
            }

            var newId = origin.NewValue?.Resolve(store.Read);

            // Like Git, does not write that "HEAD" designates a branch that does not exist yet.
            if (newId is not null || origin.NewValue?.Target is null)
            {
                store.Reflog.Append(change.File, origin.OldId, newId, _committer!, change.Message);
            }
        }

        if (change.NeedsWrite)
        {
            for (var i = 1; ; i++)
            {
                try
                {
                    change.Lock!.Commit();
                    change.IsWritten = true;
                    return;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException
                    && i < MaxAttempts
                    && Directory.Exists(change.File.Path)
                    && EmptyDirectories.Remove(change.File.Path))
                {
                    // An empty directory was in the way.
                }
            }
        }
    }

    /// <summary>What happens to a reference.</summary>
    private sealed class Change(GitPath name, ReferenceFile file, ReferenceValue? newValue, byte[]? message)
    {
        public GitPath Name { get; } = name;

        public ReferenceFile File { get; } = file;

        public ReferenceValue? NewValue { get; } = newValue;

        public byte[]? Message { get; } = message;

        public ReferenceValue? Expected { get; init; }

        public bool FollowsSymbolic { get; init; }

        /// <summary>The symbolic reference that led to this one.</summary>
        public Change? Through { get; init; }

        /// <summary>The number of symbolic references that led to this one.</summary>
        public int Depth { get; init; }

        /// <summary>The reference that is changed instead of this one, of which only the log changes.</summary>
        public Change? Referent { get; set; }

        public bool IsDeletion => NewValue is null && Referent is null;

        public LockFile? Lock { get; set; }

        /// <summary>The previous object, or null if there was none.</summary>
        public ObjectId? OldId { get; set; }

        /// <summary>Whether the lock contains the new value.</summary>
        public bool NeedsWrite { get; set; }

        public bool IsWritten { get; set; }

        public bool IsLogged { get; set; }
    }
}
