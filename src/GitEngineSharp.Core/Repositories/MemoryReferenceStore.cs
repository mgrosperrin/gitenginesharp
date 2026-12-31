namespace GitEngineSharp.Repositories;

/// <summary>What a reference contains: an ID, or the name of another reference.</summary>
internal readonly record struct ReferenceValue(ObjectId? Id, GitPath? Target)
{
    public static ReferenceValue To(ObjectId id) => new(id, null);

    public static ReferenceValue To(GitPath target) => new(null, target);
}

/// <summary>The references of an in-memory repository. They are replaced as a whole: readers always see a coherent state.</summary>
internal sealed class MemoryReferenceStore
{
    /// <summary>The number of symbolic references that Git follows.</summary>
    private const int MaxDepth = 5;

    private volatile IReadOnlyDictionary<GitPath, ReferenceValue> _values = new Dictionary<GitPath, ReferenceValue>();

    public IReadOnlyDictionary<GitPath, ReferenceValue> Values
    {
        get => _values;
        set => _values = value;
    }

    public GitReference? Find(GitPath name)
    {
        var values = _values;
        return values.TryGetValue(name, out var value) ? Create(values, name, value) : null;
    }

    public IReadOnlyList<GitReference> List(GitPath prefix)
    {
        var values = _values;
        return [.. values.Where(v => v.Key.Bytes.StartsWith(prefix.Bytes)).OrderBy(v => v.Key).Select(v => Create(values, v.Key, v.Value))];
    }

    private static GitReference Create(IReadOnlyDictionary<GitPath, ReferenceValue> values, GitPath name, ReferenceValue value)
    {
        var current = value;
        for (var i = 0; current.Target is { } target; i++)
        {
            if (i == MaxDepth)
            {
                throw new GitInvalidDataException("Symbolic references form a chain that is too long.");
            }

            if (!values.TryGetValue(target, out current))
            {
                return new GitReference(name, null, value.Target);
            }
        }

        return new GitReference(name, current.Id, value.Target);
    }
}
