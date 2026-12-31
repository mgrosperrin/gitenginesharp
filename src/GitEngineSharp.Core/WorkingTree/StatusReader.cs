using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using GitEngineSharp.History;
using GitEngineSharp.References;
using GitEngineSharp.Repositories;
using GitEngineSharp.Staging;

namespace GitEngineSharp.WorkingTree;

/// <summary>Compares the last commit, the index and the working tree of a repository, like "git status".</summary>
internal sealed class StatusReader(DiskRepository repository, IObjectStore objects, IReferenceStore references)
{
    /// <summary>
    /// The clock of the file system can be late, or count by two seconds. A file that changed so recently could change again without any
    /// visible effect.
    /// </summary>
    private const int StampMargin = 2;

    /// <summary>Reads the state.</summary>
    /// <exception cref="ArgumentException">The options contradict each other.</exception>
    /// <exception cref="GitFeatureNotSupportedException">
    /// The index is split or sparse, a sparse checkout is active, or a file that may have changed needs a filter or an encoding that is not
    /// supported.
    /// </exception>
    /// <exception cref="GitException">There is no working tree, or something in the repository is invalid.</exception>
    /// <exception cref="IOException">A file or a directory cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">A file or a directory cannot be read.</exception>
    public GitStatus Read(GitStatusOptions options, CancellationToken cancellationToken)
    {
        if (repository.WorkTree is not { } workTree)
        {
            throw new GitException("The repository has no working tree.");
        }

        if (!Directory.Exists(workTree))
        {
            throw new DirectoryNotFoundException($"The working tree '{workTree}' does not exist.");
        }

        var untrackedMode = options.UntrackedFiles ?? ReadDefaultMode();
        if (untrackedMode == GitUntrackedFilesMode.None && options.IgnoredFiles != GitIgnoredFilesMode.None)
        {
            throw new ArgumentException(
                "Ignored files cannot be listed without the untracked ones, which the options or 'status.showUntrackedFiles' exclude.", nameof(options));
        }

        var startSeconds = FileStamp.Split(DateTime.UtcNow).Seconds;
        var indexFile = IndexFile.Create(repository);
        var index = indexFile.Read(cancellationToken);
        CheckSparse(repository, index);

        var head = references.Find("HEAD") ?? throw new GitException("The repository has no HEAD.");
        var headTreeId = head.TargetId is { } id ? new CommitGraph(objects).Get(id, cancellationToken).TreeId : default(ObjectId?);
        var differences = IndexTreeComparer.Compare(headTreeId, index, ReadTree, cancellationToken);
        FileChange[] changes = [];
        var untracked = new UntrackedFiles([], []);
        RunInParallel(() => Parallel.Invoke(
            () => changes = CompareFiles(index, headTreeId, cancellationToken),
            () => untracked = WorkingTreeWalker.Walk(repository, index, untrackedMode, options.IgnoredFiles, cancellationToken)));
        var status = new GitStatus
        {
            Branch = head.SymbolicTarget,
            HeadId = head.TargetId,
            Upstream = head.SymbolicTarget is { } branch
                ? UpstreamFinder.Find(repository.Configuration, objects, references, branch, head.TargetId, cancellationToken)
                : null,
            Operations = OperationFinder.Find(repository.Location),
            Entries = CreateEntries(index, differences, changes, untracked),
        };
        if (options.UpdatesIndex)
        {
            UpdateIndex(indexFile, index, changes, startSeconds, cancellationToken);
        }

        return status;
    }

    /// <summary>Runs an action that uses several threads. The caller gets the same exceptions as without them.</summary>
    private static void RunInParallel(Action action)
    {
        try
        {
            action();
        }
        catch (AggregateException e)
        {
            ExceptionDispatchInfo.Throw(e.Flatten().InnerExceptions[0]);
        }
    }

    private static List<GitStatusEntry> CreateEntries(
        StagingIndex index, List<IndexTreeDifference> differences, FileChange[] changes, UntrackedFiles untracked)
    {
        var result = new List<GitStatusEntry>();
        var staged = differences.ToDictionary(d => d.Path);
        for (var i = 0; i < changes.Length;)
        {
            var entry = index.Entries[i];
            var end = i + 1;
            while (end < changes.Length && index.Entries[end].Path == entry.Path)
            {
                end++;
            }

            staged.Remove(entry.Path, out var difference);
            if (entry.Stage != 0)
            {
                result.Add(CreateConflict(index.Entries[i..end], changes.AsSpan(i..end)));
            }
            else if (changes[i].Status != GitFileStatus.Unchanged || difference != default)
            {
                result.Add(CreateChange(entry, difference, changes[i]));
            }

            i = end;
        }

        // What remains is not in the index.
        result.AddRange(staged.Values.Select(d => CreateChange(null, d, default)));
        Add(untracked.Untracked, GitFileStatus.Untracked);
        Add(untracked.Ignored, GitFileStatus.Ignored);
        return [.. result.OrderBy(e => e.Path)];

        void Add(IReadOnlyList<GitPath> paths, GitFileStatus status) => result.AddRange(paths
            .Where(p => !IsTrackedFile(p))
            .Select(p => new GitStatusEntry(p) { WorkingTreeStatus = status }));

        // As in Git, a directory that replaces a tracked file is only shown as a deleted file.
        bool IsTrackedFile(GitPath path) =>
            path.Bytes[^1] == '/' && new GitPath(path.Memory[..^1]) is var file && Enumerable.Range(0, 4).Any(s => index.Find(file, s) is not null);
    }

    private static GitStatusEntry CreateChange(IndexEntry? entry, IndexTreeDifference difference, FileChange change)
    {
        var isKnown = entry is { IsIntentToAdd: false };

        // Without a difference, the last commit has what the index has.
        var (headMode, headId) = difference.Tree is { } tree ? (tree.Mode, tree.Id)
            : isKnown && difference == default ? (entry!.Mode, entry.Id)
            : (GitFileMode.None, default(ObjectId?));
        var (indexMode, indexId) = isKnown ? (entry!.Mode, entry.Id) : (GitFileMode.None, default(ObjectId?));
        return new GitStatusEntry(entry?.Path ?? difference.Path)
        {
            IndexStatus = difference == default ? GitFileStatus.Unchanged
                : headMode == GitFileMode.None ? GitFileStatus.Added
                : indexMode == GitFileMode.None ? GitFileStatus.Deleted
                : HaveSameType(headMode, indexMode) ? GitFileStatus.Modified
                : GitFileStatus.TypeChanged,
            WorkingTreeStatus = change.Status,
            HeadMode = headMode,
            HeadId = headId,
            IndexMode = indexMode,
            IndexId = indexId,
            WorkingTreeMode = change.Mode,
        };
    }

    private static bool HaveSameType(GitFileMode left, GitFileMode right) =>
        left == right || (left is GitFileMode.File or GitFileMode.Executable && right is GitFileMode.File or GitFileMode.Executable);

    private static GitStatusEntry CreateConflict(ReadOnlySpan<IndexEntry> entries, ReadOnlySpan<FileChange> changes)
    {
        const int Base = 1;
        const int Ours = 2;
        const int Theirs = 4;
        var stages = 0;
        var mode = changes[0].Mode;
        for (var i = 0; i < entries.Length; i++)
        {
            stages |= 1 << (entries[i].Stage - 1);

            // If the file system cannot tell the mode, that of our side is preferred.
            mode = entries[i].Stage == 2 ? changes[i].Mode : mode;
        }

        return new GitStatusEntry(entries[0].Path)
        {
            IndexStatus = GitFileStatus.Conflicted,
            WorkingTreeStatus = GitFileStatus.Conflicted,
            WorkingTreeMode = mode,
            Conflict = stages switch
            {
                Base => GitConflictKind.BothDeleted,
                Ours => GitConflictKind.AddedByUs,
                Theirs => GitConflictKind.AddedByThem,
                Base | Ours => GitConflictKind.DeletedByThem,
                Base | Theirs => GitConflictKind.DeletedByUs,
                Ours | Theirs => GitConflictKind.BothAdded,
                _ => GitConflictKind.BothModified,
            },
        };
    }

    /// <summary>Records what was compared, only if nothing prevents it: nobody has asked for a change of the repository.</summary>
    private static void UpdateIndex(IndexFile file, StagingIndex index, FileChange[] changes, uint startSeconds, CancellationToken cancellationToken)
    {
        var verified = Enumerable.Range(0, changes.Length)
            .Where(i => changes[i].VerifiedStamp is { } stamp && (long)stamp.ModificationSeconds + StampMargin < startSeconds)
            .ToList();
        if (verified.Count == 0 || index.HasOtherCaches)
        {
            return;
        }

        try
        {
            using var locked = file.Lock(cancellationToken);
            if (!locked.IsSameAs(index))
            {
                return;
            }

            foreach (var i in verified)
            {
                var (path, known) = (index.Entries[i].Path, index.Entries[i].Stamp);
                var stamp = changes[i].VerifiedStamp!.Value;

                // The properties that .NET does not give can still be the right ones, and Git would use them.
                locked.Index.SetStamp(path, OperatingSystem.IsWindows() ? stamp : known with
                {
                    ModificationSeconds = stamp.ModificationSeconds,
                    ModificationNanoseconds = stamp.ModificationNanoseconds,
                    Size = stamp.Size,
                });
            }

            locked.Commit(cancellationToken);
        }
        catch (Exception e) when (e is GitException or IOException or UnauthorizedAccessException)
        {
            // Another program uses the index, or it cannot be written. The result is right without that.
        }
    }

    /// <summary>
    /// Refuses the cases in which files that are deliberately missing change the result: Git then reads ".gitignore" files in the index, and
    /// looks again at the files that came back.
    /// </summary>
    public static void CheckSparse(DiskRepository repository, StagingIndex index)
    {
        var isSparse = repository.Configuration.GetBoolean("core.sparseCheckout") == true;
        foreach (var entry in index.Entries)
        {
            if (entry.IsSkippedInWorkTree
                && (isSparse || entry.Path.Bytes[(entry.Path.Bytes.LastIndexOf((byte)'/') + 1)..].SequenceEqual(".gitignore"u8)))
            {
                throw new GitFeatureNotSupportedException(
                    GitFeature.SparseCheckout,
                    $"the file '{entry.Path}', which must not be in the working tree",
                    "'git sparse-checkout disable' brings all the files back.");
            }
        }
    }

    private GitUntrackedFilesMode ReadDefaultMode()
    {
        const string Key = "status.showUntrackedFiles";
        return repository.Configuration.GetAll(Key) is not [.., var last] ? GitUntrackedFilesMode.Normal
            : last.Value switch
            {
                "no" => GitUntrackedFilesMode.None,
                "normal" => GitUntrackedFilesMode.Normal,
                "all" => GitUntrackedFilesMode.All,
                _ => repository.Configuration.GetBoolean(Key) == true ? GitUntrackedFilesMode.Normal : GitUntrackedFilesMode.None,
            };
    }

    private GitTree ReadTree(ObjectId id, CancellationToken cancellationToken)
    {
        if (objects.Read(id, cancellationToken) is not { } value)
        {
            // Git knows the empty tree even if it is not in the repository.
            var empty = GitTree.Create([], id.Algorithm);
            return id == empty.Id ? empty : throw new GitObjectNotFoundException(id);
        }

        var tree = value.Type == GitObjectType.Tree
            ? GitTree.Parse(value.Content, id.Algorithm)
            : throw new GitInvalidDataException($"The object {id} is of type {value.Type}, not {GitObjectType.Tree}.");
        return tree.Id == id ? tree : throw new GitInvalidDataException($"The content of the object {id} is corrupted.");
    }

    /// <summary>Compares each entry with the file at its path. The result has the same order as the entries.</summary>
    private FileChange[] CompareFiles(StagingIndex index, ObjectId? headTreeId, CancellationToken cancellationToken)
    {
        const int BatchLength = 256;
        var comparer = new WorkingTreeComparer(repository, objects, index, () => headTreeId is { } id ? ReadTree(id, cancellationToken) : null);
        var changes = new FileChange[index.Entries.Length];
        Parallel.ForEach(
            Partitioner.Create(0, Math.Max(1, changes.Length), BatchLength),
            new ParallelOptions { CancellationToken = cancellationToken },
            range =>
            {
                for (var i = range.Item1; i < Math.Min(range.Item2, changes.Length); i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    changes[i] = comparer.Compare(index.Entries[i], cancellationToken);
                }
            });
        return changes;
    }
}
