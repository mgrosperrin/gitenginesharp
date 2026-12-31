using System.Runtime.InteropServices;
using GitEngineSharp.Files;

namespace GitEngineSharp.Attributes;

/// <summary>Finds the attributes of paths. The files are read once: the instance must not outlive a change of one of them.</summary>
/// <remarks>This class cannot be used by several threads at the same time.</remarks>
internal sealed class AttributeReader
{
    private readonly Func<GitPath, AttributeContent?> _read;
    private readonly AttributeSources _sources;
    private readonly bool _ignoreCase;
    private readonly Action<string>? _warn;
    private readonly Dictionary<GitPath, Level> _levels = [];
    private readonly Dictionary<string, AttributeAssignment[]> _macros = new(StringComparer.Ordinal);

    /// <param name="read">
    /// Gives the content of an attributes file from its path, or null if it does not exist. This choice between the working tree, the index and a
    /// tree depends on the operation.
    /// </param>
    /// <param name="sources">The files that do not depend on the directory, or null for none.</param>
    /// <param name="ignoreCase">Whether patterns ignore the case of ASCII letters, like "core.ignoreCase".</param>
    /// <param name="warn">Receives a text for each thing that is ignored.</param>
    public AttributeReader(
        Func<GitPath, AttributeContent?> read, AttributeSources? sources = null, bool ignoreCase = false, Action<string>? warn = null)
    {
        _read = read;
        _sources = sources ?? new AttributeSources();
        _ignoreCase = ignoreCase;
        _warn = warn;
    }

    private static ReadOnlySpan<byte> FileName => ".gitattributes"u8;

    /// <summary>Whether a path is that of an attributes file.</summary>
    public static bool IsAttributesFile(GitPath path) => path.Bytes[(path.Bytes.LastIndexOf((byte)'/') + 1)..].SequenceEqual(FileName);

    /// <summary>Finds the attributes of a file.</summary>
    /// <param name="path">The path from the root of the working tree. The file does not need to exist.</param>
    public AttributeSet Get(GitPath path)
    {
        var level = GetLevel(path.Memory[..Math.Max(0, path.Bytes.LastIndexOf((byte)'/'))]);
        var values = new Dictionary<string, AttributeValue>(StringComparer.Ordinal);

        // From the highest precedence to the lowest one: the first value of an attribute is kept.
        Apply(_sources.Repository, path.Bytes, values);
        for (var current = level; current is not null; current = current.Parent)
        {
            Apply(current.File, path.Bytes[current.PrefixLength..], values);
        }

        Apply(_sources.User, path.Bytes, values);
        Apply(_sources.System, path.Bytes, values);
        return new AttributeSet(values);
    }

    private void Apply(AttributeFile? file, ReadOnlySpan<byte> path, Dictionary<string, AttributeValue> values)
    {
        for (var i = (file?.Rules.Count ?? 0) - 1; i >= 0; i--)
        {
            var rule = file!.Rules[i];
            if (rule.Pattern.IsMatch(path, isDirectory: false))
            {
                Apply(rule.Assignments, values);
            }
        }
    }

    /// <summary>Gives attributes that have no value yet. Those of a macro come just after it. Without recursion: the depth is hostile.</summary>
    private void Apply(AttributeAssignment[] assignments, Dictionary<string, AttributeValue> values)
    {
        var pending = new Stack<(AttributeAssignment[] Assignments, int Count)>();
        pending.Push((assignments, assignments.Length));
        while (pending.TryPop(out var current))
        {
            if (current.Count == 0)
            {
                continue;
            }

            pending.Push((current.Assignments, current.Count - 1));
            var (name, value) = current.Assignments[current.Count - 1];
            ref var known = ref CollectionsMarshal.GetValueRefOrAddDefault(values, name, out var exists);
            if (!exists)
            {
                known = value;
                if (value.IsSet && _macros.TryGetValue(name, out var macro))
                {
                    pending.Push((macro, macro.Length));
                }
            }
        }
    }

    /// <summary>Reads the attributes files of a directory and of its parents, from the root.</summary>
    private Level GetLevel(ReadOnlyMemory<byte> directory)
    {
        if (_levels.TryGetValue(new GitPath(directory), out var level))
        {
            return level;
        }

        level = GetRoot();
        for (var length = 0; length < directory.Length;)
        {
            var separator = directory.Span[(length + 1)..].IndexOf((byte)'/');
            length = separator < 0 ? directory.Length : length + 1 + separator;
            if (!_levels.TryGetValue(new GitPath(directory[..length]), out var next))
            {
                // Copied, because the memory of the path belongs to the caller.
                var prefix = new byte[length + 1];
                directory.Span[..length].CopyTo(prefix);
                prefix[length] = (byte)'/';
                next = new Level(ReadFile(prefix), prefix.Length, level);
                _levels.Add(new GitPath(prefix.AsMemory(0, length)), next);
            }

            level = next;
        }

        return level;
    }

    private Level GetRoot()
    {
        if (!_levels.TryGetValue(default, out var root))
        {
            root = new Level(ReadFile([]), 0, null);
            foreach (var file in new[] { AttributeFile.BuiltIn, _sources.System, _sources.User, root.File, _sources.Repository })
            {
                foreach (var (name, assignments) in file?.Macros ?? new Dictionary<string, AttributeAssignment[]>())
                {
                    _macros[name] = assignments;
                }
            }

            _levels.Add(default, root);
        }

        return root;
    }

    private AttributeFile? ReadFile(byte[] prefix)
    {
        var path = new GitPath((byte[])[.. prefix, .. FileName]);
        return _read(path) is { } content
            ? AttributeFile.Parse(content, path.ToString(), allowsMacros: prefix.Length == 0, _ignoreCase, _warn)
            : null;
    }

    private sealed record Level(AttributeFile? File, int PrefixLength, Level? Parent);
}
