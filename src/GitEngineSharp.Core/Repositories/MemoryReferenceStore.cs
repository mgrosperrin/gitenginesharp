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

    public ReferenceValue? Read(GitPath name) => _values.TryGetValue(name, out var value) ? value : null;

    public string? GetObstacle(GitPath name) => null;

    /// <inheritdoc/>
    /// <remarks>Only one thread at a time can use this method. Symbolic references are never followed.</remarks>
    public void Update(IReadOnlyCollection<ReferenceUpdate> updates, Action? beforeCommit, CancellationToken cancellationToken)
    {
        var values = new Dictionary<GitPath, ReferenceValue>(_values);
        foreach (var update in updates)
        {
            var old = values.TryGetValue(update.Name, out var value) ? value.Resolve(Read) : null;
            if (update.Expected?.Id is { } expected && (old ?? ObjectId.Null(expected.Algorithm)) != expected)
            {
                throw new ReferenceChangedException(
                    $"The reference '{UntrustedText.Neutralize(update.Name.ToString())}' designates {old?.ToString() ?? "nothing"} instead of {expected}.");
            }

            if (update.NewValue is { } newValue)
            {
                values[update.Name] = newValue;
            }
            else
            {
                values.Remove(update.Name);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        beforeCommit?.Invoke();
        _values = values;
    }

    private static GitReference Create(IReadOnlyDictionary<GitPath, ReferenceValue> values, GitPath name, ReferenceValue value) =>
        new(name, value.Resolve(n => values.TryGetValue(n, out var next) ? next : null), value.Target);
}
