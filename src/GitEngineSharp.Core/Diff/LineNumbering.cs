using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace GitEngineSharp.Diff;

/// <summary>Gives the same number to identical lines, so that lines are then compared at no cost.</summary>
internal sealed class LineNumbering
{
    private readonly Dictionary<ReadOnlyMemory<byte>, int> _ids = new(new LineComparer());

    /// <summary>The number of different lines met so far. Every ID is smaller.</summary>
    public int Count => _ids.Count;

    public int[] GetIds(LineSet lines, CancellationToken cancellationToken)
    {
        var ids = new int[lines.Count];
        for (var i = 0; i < ids.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ref var id = ref CollectionsMarshal.GetValueRefOrAddDefault(_ids, lines[i], out var exists);
            if (!exists)
            {
                id = _ids.Count - 1;
            }

            ids[i] = id;
        }

        return ids;
    }

    private sealed class LineComparer : IEqualityComparer<ReadOnlyMemory<byte>>
    {
        public bool Equals(ReadOnlyMemory<byte> x, ReadOnlyMemory<byte> y) => x.Span.SequenceEqual(y.Span);

        /// <remarks>
        /// The hash of strings is keyed with a secret drawn at random by the process: nobody can prepare lines that collide.
        /// </remarks>
        public int GetHashCode([DisallowNull] ReadOnlyMemory<byte> obj)
        {
            var line = obj.Span;
            var hash = string.GetHashCode(MemoryMarshal.Cast<byte, char>(line));
            return int.IsOddInteger(line.Length) ? (hash * 31) + line[^1] : hash;
        }
    }
}
