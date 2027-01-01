using GitEngineSharp.Diff;
using GitEngineSharp.Features;
using GitEngineSharp.History;
using GitEngineSharp.Merging;
using GitEngineSharp.Packs;
using GitEngineSharp.References;
using GitEngineSharp.Repositories;
using GitEngineSharp.WorkingTree;

namespace GitEngineSharp;

/// <summary>
/// The objects and the references of a repository, on the disk or in memory. Several threads can read it, even during a fetch: references
/// only change at the end, when all that they need is there.
/// </summary>
/// <remarks>
/// <para>
/// Reading is synchronous, since everything is local. The content of an object is always checked against its ID: when it is received,
/// then when it is read.
/// </para>
/// <para>
/// A repository on the disk is used as Git would use it: Git and other programs can use it at the same time, and their changes are visible
/// at once, except those of the configuration, after <see cref="GitConfiguration.Reload"/>. The files of the repository can be unreadable:
/// besides the exceptions of each method, reading can then give an <see cref="IOException"/> or an <see cref="UnauthorizedAccessException"/>.
/// </para>
/// </remarks>
public sealed partial class GitRepository : IDisposable
{
    internal GitRepository(GitHashAlgorithm algorithm)
        : this(new MemoryObjectStore(algorithm))
    {
    }

    internal GitRepository(IRepositoryObjects objects)
        : this(objects, new MemoryReferenceStore(), null)
    {
    }

    private GitRepository(IRepositoryObjects objects, IReferenceStore references, DiskRepository? disk) =>
        (Objects, References, Disk) = (objects, references, disk);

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

    /// <summary>The configuration of Git, with that of this repository, or null if the repository is in memory.</summary>
    public GitConfiguration? Configuration => Disk?.Configuration;

    /// <summary>The directory of the files that the user edits, or null if the repository is bare or in memory.</summary>
    public string? WorkingDirectory => Disk?.WorkTree;

    /// <summary>
    /// The directory of the repository itself, usually ".git", or null if the repository is in memory. An additional worktree has its own
    /// one, in that of the repository.
    /// </summary>
    public string? GitDirectory => Disk?.Location.GitDirectory;

    /// <summary>
    /// Whether the methods that follow the history can work: <see cref="GetHistory(ObjectId, GitHistoryOptions?, CancellationToken)"/>,
    /// <see cref="CountHistory"/>, <see cref="FindMergeBases"/> and <see cref="FindNearestTag"/>. False if the repository replaces some
    /// objects by others ("refs/replace/" or "info/grafts"), unless <see cref="GitRepositoryOptions.ReplacementReferences"/> is ignored.
    /// </summary>
    public bool IsHistorySupported => IsSupported(CheckHistory);

    /// <summary>
    /// Whether the forms of <see cref="MergeTrees(ObjectId, ObjectId, GitTreeMergeOptions?, CancellationToken)"/> can work. False in the same
    /// cases as <see cref="IsHistorySupported"/>, or if "merge.renormalize" is true. The files are not examined: one of them can still need an
    /// external program, if the attribute "merge" or "merge.default" gives one and both sides have changed the file. The merge then fails, but
    /// it has changed nothing.
    /// </summary>
    public bool IsMergeTreesSupported => IsSupported(CheckMerge);

    /// <summary>
    /// Whether <see cref="GetStatus"/> can work. False if there is no working directory, or in the same cases as
    /// <see cref="IsHistorySupported"/>. The files are not examined: one of them can still need a feature that is not supported.
    /// </summary>
    public bool IsStatusSupported => WorkingDirectory is not null && IsHistorySupported;

    internal IRepositoryObjects Objects { get; }

    internal IReferenceStore References { get; }

    /// <summary>The files of the repository, or null if it is in memory.</summary>
    internal DiskRepository? Disk { get; }

    /// <summary>What to do with features that are not supported.</summary>
    internal GitRepositoryOptions Options => Disk?.Options ?? new GitRepositoryOptions();

    /// <summary>Allows one change at a time.</summary>
    internal SemaphoreSlim ChangeLock { get; } = new(1);

    /// <summary>Opens a repository on the disk.</summary>
    /// <param name="path">
    /// The working directory, or the directory of the repository itself. Its parents are not searched: see <see cref="Find"/>.
    /// </param>
    /// <param name="options">What to do with features that are not supported, or null to fail.</param>
    /// <returns>The repository, to dispose of after use.</returns>
    /// <exception cref="GitFeatureNotSupportedException">The format of the repository is not supported.</exception>
    /// <exception cref="GitException">
    /// There is no repository, or it is invalid. It can also belong to another user: like Git, this is refused unless "safe.directory" allows
    /// it, since its configuration could be hostile.
    /// </exception>
    /// <exception cref="IOException">A file cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">A file cannot be read.</exception>
    public static GitRepository Open(string path, GitRepositoryOptions? options = null) =>
        Open(path, options, RepositoryEnvironment.Read(Environment.GetEnvironmentVariable));

    /// <summary>Finds the repository that contains a directory, by searching this directory then its parents, like Git.</summary>
    /// <param name="path">The directory.</param>
    /// <returns>The path to give to <see cref="Open(string, GitRepositoryOptions?)"/>, or null if there is no repository.</returns>
    /// <exception cref="GitException">
    /// A ".git" file is invalid, or the configuration forbids using a bare repository that was not designated explicitly.
    /// </exception>
    /// <exception cref="IOException">A file cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">A file cannot be read.</exception>
    public static string? Find(string path) => DiskRepository.Find(path, RepositoryEnvironment.Read(Environment.GetEnvironmentVariable));

    /// <summary>Creates an empty repository on the disk, like "git init", and opens it.</summary>
    /// <param name="path">The working directory, or the directory of the repository if it is bare. It is created if necessary.</param>
    /// <param name="options">What to create, or null for the default choices of Git.</param>
    /// <returns>The repository, to dispose of after use.</returns>
    /// <exception cref="ArgumentException">The name of the first branch is invalid.</exception>
    /// <exception cref="GitException">There is already a repository, or the configuration asks for something that is not supported.</exception>
    /// <exception cref="IOException">A file cannot be written.</exception>
    /// <exception cref="UnauthorizedAccessException">A file cannot be written.</exception>
    public static GitRepository Create(string path, GitRepositoryCreationOptions? options = null) =>
        Create(path, options ?? new GitRepositoryCreationOptions(), RepositoryEnvironment.Read(Environment.GetEnvironmentVariable));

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
    /// <exception cref="GitFeatureNotSupportedException">The repository replaces objects: see <see cref="IsHistorySupported"/>.</exception>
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
    /// <exception cref="GitFeatureNotSupportedException">The repository replaces objects: see <see cref="IsHistorySupported"/>.</exception>
    /// <exception cref="GitObjectNotFoundException">An object is not in the repository.</exception>
    /// <exception cref="GitTruncatedHistoryException">During the enumeration: the history is truncated, and more of it is needed.</exception>
    /// <exception cref="GitException">An ID does not designate a commit, or a commit is corrupted.</exception>
    public IEnumerable<GitCommit> GetHistory(
        IEnumerable<ObjectId> tipIds, GitHistoryOptions? options = null, CancellationToken cancellationToken = default)
    {
        CheckHistory().ThrowIfUnsupported();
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
    /// <exception cref="GitFeatureNotSupportedException">The repository replaces objects: see <see cref="IsHistorySupported"/>.</exception>
    /// <exception cref="GitObjectNotFoundException">An object is not in the repository.</exception>
    /// <exception cref="GitTruncatedHistoryException">The history is truncated, and what is missing could change the result.</exception>
    /// <exception cref="GitException">An ID does not designate a commit, or a commit is corrupted.</exception>
    public IReadOnlyList<ObjectId> FindMergeBases(ObjectId firstId, ObjectId secondId, CancellationToken cancellationToken = default)
    {
        CheckHistory().ThrowIfUnsupported();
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
    /// <exception cref="GitFeatureNotSupportedException">The repository replaces objects: see <see cref="IsHistorySupported"/>.</exception>
    /// <exception cref="GitObjectNotFoundException">An object is not in the repository.</exception>
    /// <exception cref="GitTruncatedHistoryException">The history is truncated, and what is missing could change the number.</exception>
    /// <exception cref="GitException">An ID does not designate a commit, or a commit is corrupted.</exception>
    public int CountHistory(ObjectId tipId, GitHistoryOptions? options = null, CancellationToken cancellationToken = default)
    {
        CheckHistory().ThrowIfUnsupported();
        return new HistoryWalker(new CommitGraph(Objects), [tipId], options ?? new GitHistoryOptions(), cancellationToken).Walk(cancellationToken).Count();
    }

    /// <summary>Finds the nearest tag in the history of a commit, and the number of commits since this tag, like "git describe".</summary>
    /// <param name="commitId">A commit or an annotated tag.</param>
    /// <param name="options">Which tags to consider, or null for all the annotated ones.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The tag from which there are the fewest commits, or null if there is none.</returns>
    /// <remarks>
    /// As in Git, only the ten most recent commits that have a tag are compared. The distance is exact, and thus that of
    /// "git rev-list --count". "git describe" can give a larger one if commits have the same date or a wrong one.
    /// </remarks>
    /// <exception cref="GitFeatureNotSupportedException">The repository replaces objects: see <see cref="IsHistorySupported"/>.</exception>
    /// <exception cref="GitObjectNotFoundException">An object is not in the repository.</exception>
    /// <exception cref="GitTruncatedHistoryException">The history is truncated, and what is missing could change the result.</exception>
    /// <exception cref="GitException">The ID does not designate a commit, or an object is corrupted.</exception>
    public GitNearestTag? FindNearestTag(ObjectId commitId, GitNearestTagOptions? options = null, CancellationToken cancellationToken = default)
    {
        CheckHistory().ThrowIfUnsupported();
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

    /// <summary>Compares the last commit, the index and the working directory, like "git status".</summary>
    /// <param name="options">What to look for, or null for the default choices of Git.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The state of the working directory.</returns>
    /// <remarks>
    /// Unlike Git, which only prints a warning, this method fails if a file or a directory cannot be read. This includes a path that is too
    /// long for the system, 4096 bytes from the root of the disk on Linux, and on Linux a name that is not valid UTF-8.
    /// </remarks>
    /// <exception cref="ArgumentException">The options ask for the ignored files without the untracked ones.</exception>
    /// <exception cref="GitFeatureNotSupportedException">
    /// The repository replaces objects, the index is split or sparse, a sparse checkout is active, or a file that may have changed needs a
    /// filter or an encoding that is not supported. See <see cref="GitRepositoryOptions"/>.
    /// </exception>
    /// <exception cref="GitException">
    /// The repository is bare or in memory, or something in it is invalid, such as the index or ".gitmodules".
    /// </exception>
    /// <exception cref="IOException">A file or a directory cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">A file or a directory cannot be read.</exception>
    public GitStatus GetStatus(GitStatusOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (Disk is not { WorkTree: not null } disk)
        {
            throw new GitException("The repository has no working directory: it is bare or in memory.");
        }

        CheckHistory().ThrowIfUnsupported();
        return new StatusReader(disk, Objects, References).Read(options ?? new GitStatusOptions(), cancellationToken);
    }

    /// <summary>
    /// Merges two commits, like "git merge-tree --write-tree". Nothing is written to the repository, and no working tree is needed.
    /// </summary>
    /// <param name="oursId">Our commit, or an annotated tag.</param>
    /// <param name="theirsId">The commit whose changes are added to ours.</param>
    /// <param name="options">How to merge, or null for the configuration of the repository, then the default options of Git.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The merged tree, and the conflicts. A conflict is a result, not an exception.</returns>
    /// <remarks>
    /// The common ancestor is found in the history. If there are several ones, they are merged first, as Git does. The attributes "merge" and
    /// "conflict-marker-size" are read in the ".gitattributes" files of our commit, and in the files outside it that Git also reads, such as
    /// "info/attributes". Files are merged as they are stored: neither line endings nor encodings are converted.
    /// </remarks>
    /// <exception cref="GitObjectNotFoundException">An object is not in the repository.</exception>
    /// <exception cref="GitFeatureNotSupportedException">
    /// <see cref="IsMergeTreesSupported"/> is false, or an external program should merge a file. This is only known once a file needs it, but
    /// nothing was changed.
    /// </exception>
    /// <exception cref="GitTruncatedHistoryException">The history is truncated, and what is missing could change the result.</exception>
    /// <exception cref="GitException">
    /// The commits have no common ancestor and the options do not allow it, an ID does not designate a commit, an object is corrupted, a directory
    /// to write contains a dangerous name, or there are millions of changes.
    /// </exception>
    public GitTreeMerge MergeTrees(
        ObjectId oursId, ObjectId theirsId, GitTreeMergeOptions? options = null, CancellationToken cancellationToken = default)
    {
        CheckMerge().ThrowIfUnsupported();
        return CommitMerger.Merge(this, oursId, theirsId, options ?? new GitTreeMergeOptions(), cancellationToken);
    }

    /// <summary>
    /// Merges two versions whose common ancestor is given, like "git merge-tree --write-tree --merge-base". This is how to apply to a version the
    /// changes between two others: with the parent of a commit as the common ancestor and this commit as their version, its changes are applied
    /// to ours, as "git cherry-pick" does.
    /// </summary>
    /// <param name="baseId">The common ancestor: a commit, an annotated tag or a tree, or null for an empty directory.</param>
    /// <param name="oursId">Our version: a commit, an annotated tag or a tree.</param>
    /// <param name="theirsId">The version whose changes are added to ours.</param>
    /// <param name="options">How to merge, or null for the configuration of the repository, then the default options of Git.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The merged tree, and the conflicts. A conflict is a result, not an exception.</returns>
    /// <remarks>See the other method for the attributes and the conversions. The history is not read.</remarks>
    /// <exception cref="GitObjectNotFoundException">An object is not in the repository.</exception>
    /// <exception cref="GitFeatureNotSupportedException">
    /// <see cref="IsMergeTreesSupported"/> is false, or an external program should merge a file. This is only known once a file needs it, but
    /// nothing was changed.
    /// </exception>
    /// <exception cref="GitException">
    /// An ID designates a file, an object is corrupted, a directory to write contains a dangerous name, or there are millions of changes.
    /// </exception>
    public GitTreeMerge MergeTrees(
        ObjectId? baseId,
        ObjectId oursId,
        ObjectId theirsId,
        GitTreeMergeOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        CheckMerge().ThrowIfUnsupported();
        return CommitMerger.Merge(this, baseId, oursId, theirsId, options ?? new GitTreeMergeOptions(), cancellationToken);
    }

    /// <summary>
    /// Merges a version into the result of a previous merge, without writing anything in the meantime. This is how to apply several commits one
    /// after the other, as "git rebase" and "git cherry-pick" do: each result becomes our version for the next commit.
    /// </summary>
    /// <param name="baseId">The common ancestor: a commit, an annotated tag or a tree, or null for an empty directory.</param>
    /// <param name="ours">The previous merge, made in this repository.</param>
    /// <param name="theirsId">The version whose changes are added.</param>
    /// <param name="options">How to merge, or null for the configuration of the repository, then the default options of Git.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The merged tree, and the conflicts. A conflict is a result, not an exception.</returns>
    /// <remarks>See the other methods for the attributes, the conversions and the other exceptions.</remarks>
    /// <exception cref="ArgumentException">The previous merge has conflicts: their markers would be merged as the content of the files.</exception>
    /// <exception cref="GitFeatureNotSupportedException">
    /// <see cref="IsMergeTreesSupported"/> is false, or an external program should merge a file. This is only known once a file needs it, but
    /// nothing was changed.
    /// </exception>
    public GitTreeMerge MergeTrees(
        ObjectId? baseId,
        GitTreeMerge ours,
        ObjectId theirsId,
        GitTreeMergeOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ours);
        if (!ours.IsClean)
        {
            throw new ArgumentException("The conflicts of the previous merge must be solved before another one.", nameof(ours));
        }

        CheckMerge().ThrowIfUnsupported();
        return CommitMerger.Merge(this, baseId, ours, theirsId, options ?? new GitTreeMergeOptions(), cancellationToken);
    }

    /// <summary>Closes the files and releases the memory. The repository must no longer be used.</summary>
    public void Dispose()
    {
        Objects.Dispose();
        ChangeLock.Dispose();
    }

    /// <summary>The size of a file, without reading its content.</summary>
    /// <exception cref="GitObjectNotFoundException">The object is not in the repository.</exception>
    /// <exception cref="GitInvalidDataException">The object is corrupted.</exception>
    internal long ReadLength(ObjectId id) => Objects.FindLength(id) ?? throw new GitObjectNotFoundException(id);

    /// <summary>Finds the tree that an ID designates, whether directly or through a commit or a tag. Null is an empty directory.</summary>
    /// <exception cref="GitObjectNotFoundException">An object is not in the repository.</exception>
    /// <exception cref="GitException">The ID designates a file, or an object is corrupted.</exception>
    internal ObjectId? FindTree(ObjectId? id, CancellationToken cancellationToken)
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

    internal static GitRepository Open(string path, GitRepositoryOptions? options, RepositoryEnvironment environment)
    {
        var disk = DiskRepository.Open(path, options ?? new GitRepositoryOptions(), environment);
        var references = new DiskReferenceStore(disk);
        return new GitRepository(
            new DiskObjectStore(disk.Location.CommonDirectory, disk.Format.HashAlgorithm, DiskObjectOptions.Read(disk.Configuration), PackLimits.Default),
            references,
            disk);
    }

    internal static GitRepository Create(string path, GitRepositoryCreationOptions options, RepositoryEnvironment environment)
    {
        RepositoryCreator.Create(path, options.IsBare, options.FirstBranch, options.HashAlgorithm, environment);
        return Open(path, options.RepositoryOptions, environment);
    }

    private static bool IsSupported(Func<OperationSupport> check)
    {
        try
        {
            return check().IsSupported;
        }
        catch (Exception e) when (e is GitException or IOException or UnauthorizedAccessException)
        {
            // The methods will give the same error.
            return false;
        }
    }

    private OperationSupport CheckMerge()
    {
        var support = CheckHistory();
        if (Configuration?.GetBoolean("merge.renormalize") == true)
        {
            support.Require(GitFeature.MergeRenormalization, "'merge.renormalize'");
        }

        return support;
    }

    /// <summary>Checks whether Git would follow another history than that of the objects.</summary>
    private OperationSupport CheckHistory()
    {
        var support = new OperationSupport(Options);
        if (Disk is not null && Replacements.Find(Disk, References) is { } place)
        {
            support.Require(GitFeature.ReplacementReferences, place);
        }

        return support;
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
