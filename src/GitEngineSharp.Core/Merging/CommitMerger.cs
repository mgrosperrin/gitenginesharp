using GitEngineSharp.Attributes;
using GitEngineSharp.History;

namespace GitEngineSharp.Merging;

/// <summary>
/// Merges commits. If they have several merge bases, these are merged first, one after the other from the oldest one, into an ancestor that does
/// not exist in the history. This merge can require another one in turn.
/// </summary>
internal sealed class CommitMerger
{
    // Beyond it, the history was made to take time: a few crossed merges on each level are enough for billions of merges.
    private const int MaxAncestorMerges = 10_000;

    // Conflict markers are longer on each level.
    private const int MaxDepth = 400;

    private const int ShortIdLength = 7;

    private static readonly GitIdentity _nobody = new("GitEngineSharp", "", DateTimeOffset.UnixEpoch);

    private readonly GitTreeMergeOptions _options;
    private readonly MergeObjects _objects;
    private readonly TreeMerger _merger;

    /// <param name="objects">Receives what the merge creates.</param>
    /// <param name="ourTree">The tree of our version.</param>
    /// <param name="settings">How to merge.</param>
    /// <param name="hasPreviousMerge">Whether our version comes from a previous merge.</param>
    private CommitMerger(MergeObjects objects, ObjectId ourTree, MergeSettings settings, bool hasPreviousMerge = false)
    {
        _options = settings.Options;
        _objects = objects;
        _merger = new TreeMerger(objects, CreateAttributes(objects.Repository, ourTree, settings), settings, hasPreviousMerge);
    }

    /// <summary>Merges two commits. Their merge bases are found in the history.</summary>
    /// <exception cref="GitException">There is no common ancestor, or finding one takes too many merges.</exception>
    public static GitTreeMerge Merge(
        GitRepository repository, ObjectId oursId, ObjectId theirsId, GitTreeMergeOptions options, CancellationToken cancellationToken)
    {
        var graph = new CommitGraph(repository.Objects);
        var (ours, theirs) = (graph.Resolve(oursId, cancellationToken), graph.Resolve(theirsId, cancellationToken));
        using var objects = new MergeObjects(repository.Objects);
        return new CommitMerger(objects, ours.TreeId, new MergeSettings(repository, options)).Merge(ours, theirs, cancellationToken);
    }

    /// <summary>Merges two versions whose common ancestor is given.</summary>
    public static GitTreeMerge Merge(
        GitRepository repository, ObjectId? baseId, ObjectId oursId, ObjectId theirsId, GitTreeMergeOptions options, CancellationToken cancellationToken)
    {
        using var objects = new MergeObjects(repository.Objects);
        return Merge(repository, objects, baseId, oursId, theirsId, options, hasPreviousMerge: false, cancellationToken);
    }

    /// <summary>Merges a version into the result of a previous merge.</summary>
    public static GitTreeMerge Merge(
        GitRepository repository, ObjectId? baseId, GitTreeMerge ours, ObjectId theirsId, GitTreeMergeOptions options, CancellationToken cancellationToken)
    {
        using var objects = new MergeObjects(repository.Objects);
        objects.Add(ours.Tree);
        return Merge(repository, objects, baseId, ours.TreeId, theirsId, options, hasPreviousMerge: true, cancellationToken);
    }

    private static GitTreeMerge Merge(
        GitRepository repository,
        MergeObjects objects,
        ObjectId? baseId,
        ObjectId oursId,
        ObjectId theirsId,
        GitTreeMergeOptions options,
        bool hasPreviousMerge,
        CancellationToken cancellationToken)
    {
        // Git knows it even if the repository does not have it.
        var empty = GitTree.Create([], repository.HashAlgorithm);
        objects.Add(empty);
        var @base = objects.Repository.FindTree(baseId, cancellationToken);
        var ours = objects.Repository.FindTree(oursId, cancellationToken) ?? empty.Id;
        var theirs = objects.Repository.FindTree(theirsId, cancellationToken) ?? empty.Id;
        var merger = new CommitMerger(objects, ours, new MergeSettings(repository, options), hasPreviousMerge);
        return merger._merger.Merge(
            new TreeMergeInput(@base, ours, theirs, merger.CreateLabels(baseId?.ToString() ?? "empty tree", oursId, theirsId), Depth: 0),
            cancellationToken);
    }

    /// <summary>
    /// Reads the attributes in our tree, which is what Git finds in the working tree when it starts a merge, and in the files that the
    /// configuration gives.
    /// </summary>
    private static AttributeReader CreateAttributes(GitRepository repository, ObjectId ourTree, MergeSettings settings)
    {
        var tree = new TreeLookup(repository, ourTree);
        return new AttributeReader(
            path =>
            tree.Find(path, CancellationToken.None) is { Mode: not (GitFileMode.Directory or GitFileMode.Submodule) } entry
            && repository.ReadLength(entry.Id) < AttributeFile.MaxLength
                ? new AttributeContent(repository.ReadBlob(entry.Id).Content, IsObject: true)
                : null,
            settings.AttributeSources,
            settings.IgnoresCase);
    }

    private GitTreeMerge Merge(CommitNode ours, CommitNode theirs, CancellationToken cancellationToken)
    {
        // The history now includes the merged ancestors.
        var graph = new CommitGraph(_objects);
        var pending = new Stack<PendingMerge>();
        Start(ours, theirs);
        if (pending.Peek().Bases.Length == 0 && !_options.AllowUnrelatedHistories)
        {
            throw new GitException("The two commits have no common ancestor. This must be allowed explicitly to merge them.");
        }

        for (var count = 0; ; count++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (count > MaxAncestorMerges || pending.Count > MaxDepth)
            {
                throw new GitException("The histories of the two commits cross too many times to find their common ancestor.");
            }

            var current = pending.Peek();
            if (current.TryTakeBase(out var nextBase))
            {
                Start(graph.Get(current.Ancestor!.Value, cancellationToken), graph.Get(nextBase, cancellationToken));
                continue;
            }

            pending.Pop();
            var result = _merger.Merge(CreateInput(current, pending.Count), cancellationToken);
            if (!pending.TryPeek(out var next))
            {
                return result;
            }

            var ancestor = GitCommit.Create(result.TreeId, [current.Ours.Id, current.Theirs.Id], _nobody, _nobody, "Merged common ancestors");
            _objects.Add(ancestor);
            next.Ancestor = ancestor.Id;
            _objects.ForgetExcept(
                pending.SelectMany(p => new[] { p.Ours.TreeId, p.Theirs.TreeId, graph.Get(p.Ancestor!.Value, cancellationToken).TreeId }), cancellationToken);
        }

        void Start(CommitNode first, CommitNode second)
        {
            // The oldest one first.
            var bases = MergeBaseFinder.Find(graph, first, second, cancellationToken);
            Array.Reverse(bases);
            pending.Push(new PendingMerge(first, second, bases));
        }

        TreeMergeInput CreateInput(PendingMerge merge, int depth)
        {
            var @base = merge.Bases switch
            {
                [] => "empty tree",
                [var single] => single.ToString()[..ShortIdLength],
                _ => "merged common ancestors",
            };
            return new TreeMergeInput(
                merge.Ancestor is { } ancestor ? graph.Get(ancestor, cancellationToken).TreeId : null,
                merge.Ours.TreeId,
                merge.Theirs.TreeId,
                depth > 0
                    ? new MergeLabels(@base, "Temporary merge branch 1", "Temporary merge branch 2")
                    : CreateLabels(@base, merge.Ours.Id, merge.Theirs.Id),
                depth);
        }
    }

    private MergeLabels CreateLabels(string @base, ObjectId ours, ObjectId theirs) =>
        new(_options.BaseLabel ?? @base, _options.OursLabel ?? ours.ToString(), _options.TheirsLabel ?? theirs.ToString());

    /// <summary>Two commits to merge, once their merge bases are.</summary>
    private sealed class PendingMerge(CommitNode ours, CommitNode theirs, ObjectId[] bases)
    {
        private int _next = 1;

        public CommitNode Ours { get; } = ours;

        public CommitNode Theirs { get; } = theirs;

        public ObjectId[] Bases { get; } = bases;

        /// <summary>The merge of the first bases, or null if there is none.</summary>
        public ObjectId? Ancestor { get; set; } = bases.Length > 0 ? bases[0] : null;

        /// <summary>Takes a base that must still be merged with the ancestor.</summary>
        public bool TryTakeBase(out ObjectId id)
        {
            id = _next < Bases.Length ? Bases[_next] : default;
            return _next++ < Bases.Length;
        }
    }
}
