using System.IO.Pipelines;
using GitEngineSharp.Objects;
using GitEngineSharp.Packs;
using GitEngineSharp.Repositories;

namespace GitEngineSharp.Merging;

/// <summary>
/// The objects of a repository, and those that a merge creates. The repository does not change: these objects are forgotten with this instance.
/// </summary>
internal sealed class MergeObjects : IRepositoryObjects
{
    private readonly long _maxLength;
    private readonly long _minForgottenLength;
    private readonly IObjectStore _store;
    private readonly Dictionary<ObjectId, GitObject> _created = [];
    private long _length;
    private long _lengthAfterForgetting;

    /// <param name="store">The objects of the repository. They stay usable after this instance.</param>
    /// <param name="maxLength">The largest total size of the created objects.</param>
    /// <param name="minForgottenLength">The total size from which it is useful to forget objects.</param>
    public MergeObjects(IObjectStore store, long maxLength = 2L << 30, long minForgottenLength = 64L << 20)
    {
        _maxLength = maxLength;
        _minForgottenLength = minForgottenLength;
        _store = store;
        Repository = new GitRepository(this);
    }

    /// <summary>Reads both kinds of objects. It has no reference.</summary>
    public GitRepository Repository { get; }

    public GitHashAlgorithm Algorithm => _store.Algorithm;

    public IReadOnlySet<ObjectId> Shallow => _store.Shallow;

    public bool IsComplete => false;

    public GitObjectType? FindType(ObjectId id) => _created.TryGetValue(id, out var value) ? value.Type : _store.FindType(id);

    public long? FindLength(ObjectId id) => _created.TryGetValue(id, out var value) ? value.Content.Length : _store.FindLength(id);

    public PackObject? Read(ObjectId id, CancellationToken cancellationToken) =>
        _created.TryGetValue(id, out var value) ? new PackObject(value.Type, value.Content) : _store.Read(id, cancellationToken);

    /// <exception cref="GitException">The merge has created too much.</exception>
    public void Add(GitObject value)
    {
        if (_created.TryAdd(value.Id, value))
        {
            _length += value.Content.Length;
            if (_length > _maxLength)
            {
                throw new GitException("The merge creates too many objects to keep them in memory.");
            }
        }
    }

    /// <summary>
    /// Forgets the created files and directories that are in none of the given trees. Nothing is done until there are twice as many as after the
    /// last time, so that it takes little time.
    /// </summary>
    public void ForgetExcept(IEnumerable<ObjectId> treeIds, CancellationToken cancellationToken)
    {
        if (_length < Math.Max(_minForgottenLength, 2 * _lengthAfterForgetting))
        {
            return;
        }

        var used = new HashSet<ObjectId>();
        var pending = new Stack<ObjectId>(treeIds);
        while (pending.TryPop(out var id))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_created.TryGetValue(id, out var value) && used.Add(id) && value is GitTree tree)
            {
                foreach (var entry in tree.Entries)
                {
                    pending.Push(entry.Id);
                }
            }
        }

        foreach (var (id, value) in _created)
        {
            if (value is not GitCommit && !used.Contains(id))
            {
                _created.Remove(id);
                _length -= value.Content.Length;
            }
        }

        _lengthAfterForgetting = _length;
    }

    /// <summary>Adds the objects of the result of another merge.</summary>
    public void Add(GitTreeSnapshot tree)
    {
        foreach (var source in tree.Objects)
        {
            // A merge only gives trees and blobs, which are in memory.
            var content = source.Memory!.Value;
            Add(source.Type == GitObjectType.Tree ? GitTree.Parse(content, Algorithm) : GitBlob.Create(content, Algorithm));
        }
    }

    /// <summary>Finds an object that was created, even if the repository also has it.</summary>
    public GitObject? FindCreated(ObjectId id) => _created.GetValueOrDefault(id);

    /// <summary>Gives a repository that has some of the created objects, among the given ones, and forgets the others.</summary>
    public GitRepository Keep(IEnumerable<ObjectId> ids)
    {
        var kept = new MergeObjects(_store);
        foreach (var value in ids.Select(FindCreated).OfType<GitObject>())
        {
            kept.Add(value);
        }

        return kept.Repository;
    }

    /// <summary>Never called: a merge receives nothing from a server.</summary>
    public ValueTask<IReceivedPack> ReceiveAsync(
        PipeReader input, long maxLength, ExternalObjectReader findBase, CancellationToken cancellationToken) => throw new NotSupportedException();

    /// <summary>Never called either.</summary>
    public ValueTask<IObjectAddition> AddAsync(NewObjects objects, CancellationToken cancellationToken) => throw new NotSupportedException();

    public void Dispose()
    {
    }
}
