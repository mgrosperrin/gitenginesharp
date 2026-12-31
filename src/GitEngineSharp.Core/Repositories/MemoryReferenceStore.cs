using GitEngineSharp.References;

namespace GitEngineSharp.Repositories;

/// <summary>The references of an in-memory repository. They are replaced as a whole: readers always see a coherent state.</summary>
internal sealed class MemoryReferenceStore : IReferenceStore
{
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

    private static GitReference Create(IReadOnlyDictionary<GitPath, ReferenceValue> values, GitPath name, ReferenceValue value) =>
        new(name, value.Resolve(n => values.TryGetValue(n, out var next) ? next : null), value.Target);
}
