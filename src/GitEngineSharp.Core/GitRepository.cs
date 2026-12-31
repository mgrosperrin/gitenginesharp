using GitEngineSharp.Diff;
using GitEngineSharp.History;
using GitEngineSharp.References;
using GitEngineSharp.Repositories;

namespace GitEngineSharp;

/// <summary>
/// The objects and the references of a repository. For now, a repository only exists in memory: it comes from a server.
/// Several threads can read it, even during a fetch: references only change at the end, when all that they need is there.
/// </summary>
/// <remarks>
/// Reading is synchronous, since everything is local. The content of an object is always checked against its ID: when it is received,
/// then when it is read.
/// </remarks>
public sealed class GitRepository : IDisposable
{
    internal GitRepository(GitHashAlgorithm algorithm)
        : this(new MemoryObjectStore(algorithm))
    {
    }

    internal GitRepository(IObjectStore objects) => Objects = objects;

    /// <summary>The hash algorithm of all the IDs of the repository.</summary>
    public GitHashAlgorithm HashAlgorithm => Objects.Algorithm;

    /// <summary>"HEAD": the current branch, or a commit.</summary>
    public GitReference Head => FindReference("HEAD") ?? throw new GitException("The repository has no HEAD.");

    /// <summary>
    /// Whether the history is truncated: some commits have parents that are not in the repository. What depends on the whole history,
    /// such as a number of commits, is then not reliable.
    /// </summary>
    public bool IsShallow => Objects.Shallow.Count > 0;

    /// <summary>The commits after which the history is truncated, in no particular order.</summary>
    public IReadOnlyCollection<ObjectId> ShallowCommitIds => Objects.Shallow;

    internal IObjectStore Objects { get; }

    internal IReferenceStore References { get; } = new MemoryReferenceStore();

    /// <summary>Allows one change at a time.</summary>
    internal SemaphoreSlim ChangeLock { get; } = new(1);

    /// <summary>Finds a reference.</summary>
    /// <param name="name">The full name, such as "refs/heads/main" or "HEAD".</param>
    /// <returns>The reference, or null if it does not exist.</returns>
    public GitReference? FindReference(GitPath name) => References.Find(name);

    /// <summary>Lists references, sorted by name. "HEAD" is one of them.</summary>
    /// <param name="prefix">The start of the names, such as "refs/tags/", or nothing to list all of them.</param>
    /// <returns>The references.</returns>
    public IReadOnlyList<GitReference> GetReferences(GitPath prefix = default) => References.List(prefix);

    /// <summary>Whether an object is in the repository.</summary>
    /// <param name="id">The ID of the object.</param>
    /// <returns>True if it is there.</returns>
    public bool Contains(ObjectId id) => Objects.FindType(id) is not null;

    /// <summary>Reads a commit.</summary>
    /// <param name="id">The ID of the commit, not of a tag.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The commit.</returns>
    /// <exception cref="GitObjectNotFoundException">The object is not in the repository.</exception>
    /// <exception cref="GitException">The object is not a commit, or is corrupted.</exception>
    public GitCommit ReadCommit(ObjectId id, CancellationToken cancellationToken = default) =>
        Check(GitCommit.Parse(Read(id, GitObjectType.Commit, cancellationToken), HashAlgorithm), id);

    /// <summary>Reads a directory.</summary>
    /// <param name="id">The ID of the tree, not of a commit.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The tree. Its names come from the repository and can be hostile, such as "..".</returns>
    /// <exception cref="GitObjectNotFoundException">The object is not in the repository.</exception>
    /// <exception cref="GitException">The object is not a tree, or is corrupted.</exception>
    public GitTree ReadTree(ObjectId id, CancellationToken cancellationToken = default) =>
        Check(GitTree.Parse(Read(id, GitObjectType.Tree, cancellationToken), HashAlgorithm), id);

    /// <summary>Reads the content of a file, whole.</summary>
    /// <param name="id">The ID of the blob.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The blob. Its content is as Git stores it: a file managed by Git LFS gives its pointer.</returns>
    /// <exception cref="GitObjectNotFoundException">The object is not in the repository.</exception>
    /// <exception cref="GitException">The object is not a blob, is corrupted or exceeds 1 GB.</exception>
    public GitBlob ReadBlob(ObjectId id, CancellationToken cancellationToken = default) =>
        Check(GitBlob.Create(Read(id, GitObjectType.Blob, cancellationToken), HashAlgorithm), id);

    /// <summary>Reads an annotated tag.</summary>
    /// <param name="id">The ID of the tag.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The tag. A signature is not verified.</returns>
    /// <exception cref="GitObjectNotFoundException">The object is not in the repository.</exception>
    /// <exception cref="GitException">The object is not a tag, or is corrupted.</exception>
    public GitTag ReadTag(ObjectId id, CancellationToken cancellationToken = default) =>
        Check(GitTag.Parse(Read(id, GitObjectType.Tag, cancellationToken), HashAlgorithm), id);

    /// <summary>Finds the commit that a reference designates, whether directly or through an annotated tag.</summary>
    /// <param name="id">The ID of a commit or a tag, such as <see cref="GitReference.TargetId"/>.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The commit, or null if the tag designates something else, such as a file.</returns>
    /// <exception cref="GitObjectNotFoundException">The object is not in the repository.</exception>
    /// <exception cref="GitException">A tag is corrupted.</exception>
    public GitCommit? FindCommit(ObjectId id, CancellationToken cancellationToken = default)
    {
        var target = Objects.Peel(id, cancellationToken);
        return Objects.FindType(target) switch
        {
            null => throw new GitObjectNotFoundException(target),
            GitObjectType.Commit => ReadCommit(target, cancellationToken),
            _ => null,
        };
    }

    /// <summary>Lists a commit and its ancestors, like "git log".</summary>
    /// <param name="tipId">Where to start: a commit or an annotated tag.</param>
    /// <param name="options">Which commits to list, or null for all of them, the most recent first.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The commits. They are read during the enumeration, which can be stopped at any time.</returns>
    /// <exception cref="ArgumentException">A path is invalid.</exception>
    /// <exception cref="GitObjectNotFoundException">An object is not in the repository.</exception>
    /// <exception cref="GitTruncatedHistoryException">During the enumeration: the history is truncated, and more of it is needed.</exception>
    /// <exception cref="GitException">An ID does not designate a commit, or a commit is corrupted.</exception>
    public IEnumerable<GitCommit> GetHistory(ObjectId tipId, GitHistoryOptions? options = null, CancellationToken cancellationToken = default) =>
        GetHistory([tipId], options, cancellationToken);

    /// <summary>Lists several commits and their ancestors, each of them once, like "git log".</summary>
    /// <param name="tipIds">Where to start: commits or annotated tags.</param>
    /// <param name="options">Which commits to list, or null for all of them, the most recent first.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The commits. They are read during the enumeration, which can be stopped at any time.</returns>
    /// <exception cref="ArgumentException">A path is invalid.</exception>
    /// <exception cref="GitObjectNotFoundException">An object is not in the repository.</exception>
    /// <exception cref="GitTruncatedHistoryException">During the enumeration: the history is truncated, and more of it is needed.</exception>
    /// <exception cref="GitException">An ID does not designate a commit, or a commit is corrupted.</exception>
    public IEnumerable<GitCommit> GetHistory(
        IEnumerable<ObjectId> tipIds, GitHistoryOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tipIds);
        options ??= new GitHistoryOptions();
        var tips = tipIds.ToList();
        CreateWalker();
        return Enumerate();

        // Each enumeration needs its own walk. The first one, unused, checks the arguments now.
        HistoryWalker CreateWalker() => new(new CommitGraph(Objects), tips, options, cancellationToken);

        IEnumerable<GitCommit> Enumerate()
        {
            foreach (var id in CreateWalker().Walk(cancellationToken))
            {
                yield return ReadCommit(id, cancellationToken);
            }
        }
    }

    /// <summary>Finds the merge bases of two commits, like "git merge-base --all": the best common ancestors.</summary>
    /// <param name="firstId">A commit or an annotated tag.</param>
    /// <param name="secondId">Another one.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The commits, the most recent first. There are several after crossed merges, and none for unrelated histories.</returns>
    /// <exception cref="GitObjectNotFoundException">An object is not in the repository.</exception>
    /// <exception cref="GitTruncatedHistoryException">The history is truncated, and what is missing could change the result.</exception>
    /// <exception cref="GitException">An ID does not designate a commit, or a commit is corrupted.</exception>
    public IReadOnlyList<ObjectId> FindMergeBases(ObjectId firstId, ObjectId secondId, CancellationToken cancellationToken = default)
    {
        var graph = new CommitGraph(Objects);
        return MergeBaseFinder.Find(
            graph, graph.Resolve(firstId, cancellationToken), graph.Resolve(secondId, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// Counts a commit and its ancestors, like "git rev-list --count". With <see cref="GitHistoryOptions.Excluded"/>, this is the
    /// distance between two commits.
    /// </summary>
    /// <param name="tipId">Where to start: a commit or an annotated tag.</param>
    /// <param name="options">Which commits to count, or null for all of them.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The number of commits.</returns>
    /// <exception cref="ArgumentException">A path is invalid.</exception>
    /// <exception cref="GitObjectNotFoundException">An object is not in the repository.</exception>
    /// <exception cref="GitTruncatedHistoryException">The history is truncated, and what is missing could change the number.</exception>
    /// <exception cref="GitException">An ID does not designate a commit, or a commit is corrupted.</exception>
    public int CountHistory(ObjectId tipId, GitHistoryOptions? options = null, CancellationToken cancellationToken = default) =>
        new HistoryWalker(new CommitGraph(Objects), [tipId], options ?? new GitHistoryOptions(), cancellationToken).Walk(cancellationToken).Count();

    /// <summary>Finds the nearest tag in the history of a commit, and the number of commits since this tag, like "git describe".</summary>
    /// <param name="commitId">A commit or an annotated tag.</param>
    /// <param name="options">Which tags to consider, or null for all the annotated ones.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The tag from which there are the fewest commits, or null if there is none.</returns>
    /// <remarks>
    /// As in Git, only the ten most recent commits that have a tag are compared. The distance is exact, and thus that of
    /// "git rev-list --count". "git describe" can give a larger one if commits have the same date or a wrong one.
    /// </remarks>
    /// <exception cref="GitObjectNotFoundException">An object is not in the repository.</exception>
    /// <exception cref="GitTruncatedHistoryException">The history is truncated, and what is missing could change the result.</exception>
    /// <exception cref="GitException">The ID does not designate a commit, or an object is corrupted.</exception>
    public GitNearestTag? FindNearestTag(ObjectId commitId, GitNearestTagOptions? options = null, CancellationToken cancellationToken = default)
    {
        var graph = new CommitGraph(Objects);
        return NearestTagFinder.Find(
            this, graph, graph.Resolve(commitId, cancellationToken), options ?? new GitNearestTagOptions(), cancellationToken);
    }

    /// <summary>Lists the files that differ between two versions, like "git diff".</summary>
    /// <param name="oldId">A commit, an annotated tag or a tree, or null for an empty directory.</param>
    /// <param name="newId">Another one.</param>
    /// <param name="options">Which changes to list, or null for all of them.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The changes, in the order of the paths. Directories are not listed, only the files that they contain.</returns>
    /// <remarks>
    /// Only directories that differ are read, and never the content of a submodule. To find renames, files that were added or deleted
    /// are read too.
    /// </remarks>
    /// <exception cref="ArgumentException">A path is invalid.</exception>
    /// <exception cref="GitObjectNotFoundException">An object is not in the repository.</exception>
    /// <exception cref="GitException">
    /// An ID designates a file, an object is corrupted, or there are millions of changes, which a small hostile repository can describe.
    /// </exception>
    public GitFileChanges GetChanges(
        ObjectId? oldId, ObjectId? newId, GitDiffOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new GitDiffOptions();
        var paths = PathSelection.Create(options.Paths);
        var changes = new TreeComparer(this).Compare(
            FindTree(oldId, cancellationToken), FindTree(newId, cancellationToken), paths, cancellationToken);
        if (options.RenameDetection == GitRenameDetection.None)
        {
            return new GitFileChanges(changes, isRenameDetectionLimited: false);
        }

        var settings = new RenameSettings(
            options.RenameDetection == GitRenameDetection.RenamesAndCopies, options.MinimumSimilarity, options.RenameLimit);
        var detector = new RenameDetector(this, settings);
        return new GitFileChanges(detector.Detect(changes, cancellationToken), detector.IsLimited);
    }

    /// <summary>Releases the memory. The repository must no longer be used.</summary>
    public void Dispose()
    {
        Objects.Dispose();
        ChangeLock.Dispose();
    }

    /// <summary>The size of a file, without reading its content.</summary>
    /// <exception cref="GitObjectNotFoundException">The object is not in the repository.</exception>
    /// <exception cref="GitInvalidDataException">The object is corrupted.</exception>
    internal long ReadLength(ObjectId id) => Objects.FindLength(id) ?? throw new GitObjectNotFoundException(id);

    private ObjectId? FindTree(ObjectId? id, CancellationToken cancellationToken)
    {
        if (id is not { } given)
        {
            return null;
        }

        // Git knows the empty tree even if it is not in the repository.
        if (given == GitTree.Create([], given.Algorithm).Id)
        {
            return null;
        }

        var target = Objects.Peel(given, cancellationToken);
        var tree = Objects.FindType(target) == GitObjectType.Commit ? ReadCommit(target, cancellationToken).TreeId : target;

        // It is read even if the two trees are the same, so that an invalid ID is always an error.
        return ReadTree(tree, cancellationToken).Id;
    }

    private ReadOnlyMemory<byte> Read(ObjectId id, GitObjectType type, CancellationToken cancellationToken)
    {
        var value = Objects.FindType(id) switch
        {
            null => throw new GitObjectNotFoundException(id),
            var found when found != type => throw new GitException($"The object {id} is of type {found}, not {type}."),
            _ => Objects.Read(id, cancellationToken) ?? throw new GitObjectNotFoundException(id),
        };
        return value.Content;
    }

    private static T Check<T>(T value, ObjectId id)
        where T : GitObject =>
        value.Id == id ? value : throw new GitInvalidDataException($"The content of the object {id} is corrupted.");
}
