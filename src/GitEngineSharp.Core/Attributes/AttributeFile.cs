using System.Buffers;
using System.Text;
using GitEngineSharp.Files;

namespace GitEngineSharp.Attributes;

/// <summary>The rules and the macros of an attributes file. As in Git, an invalid line is ignored, with a warning.</summary>
internal sealed class AttributeFile
{
    /// <summary>Git ignores a file of this size or more.</summary>
    public const int MaxLength = 100 * 1024 * 1024;

    // Git ignores a line of this length or more.
    private const int MaxLineLength = 2048;

    // A hostile file could otherwise give millions of them.
    private const int MaxWarnings = 100;

    private static readonly SearchValues<byte> Blanks = SearchValues.Create(" \t\r\n"u8);
    private static readonly SearchValues<byte> NameBytes =
        SearchValues.Create("-._0123456789abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ"u8);

    private readonly List<AttributeRule> _rules = [];
    private readonly Dictionary<string, AttributeAssignment[]> _macros = new(StringComparer.Ordinal);

    // Many lines often give the same attributes.
    private readonly Dictionary<string, AttributeAssignment[]?> _assignments = new(StringComparer.Ordinal);
    private readonly string _name;
    private readonly bool _allowsMacros;
    private readonly bool _ignoreCase;
    private readonly Action<string>? _warn;
    private int _warningCount;

    private AttributeFile(string name, bool allowsMacros, bool ignoreCase, Action<string>? warn)
    {
        _name = name;
        _allowsMacros = allowsMacros;
        _ignoreCase = ignoreCase;
        _warn = warn;
    }

    private static ReadOnlySpan<byte> MacroPrefix => "[attr]"u8;

    /// <summary>What Git always knows.</summary>
    public static AttributeFile BuiltIn { get; } = Parse(
        new AttributeContent("[attr]binary -diff -merge -text"u8.ToArray(), IsObject: false), "built-in", allowsMacros: true, ignoreCase: false);

    /// <summary>The rules, in the order of the file: the last one that matches takes precedence.</summary>
    public IReadOnlyList<AttributeRule> Rules => _rules;

    /// <summary>What each macro gives.</summary>
    public IReadOnlyDictionary<string, AttributeAssignment[]> Macros => _macros;

    /// <summary>Reads the content of an attributes file.</summary>
    /// <param name="content">The content.</param>
    /// <param name="name">The name to show in warnings.</param>
    /// <param name="allowsMacros">Whether macros can be defined. This is not the case in subdirectories.</param>
    /// <param name="ignoreCase">Whether patterns ignore the case of ASCII letters.</param>
    /// <param name="warn">Receives a text for each thing that is ignored.</param>
    public static AttributeFile Parse(
        AttributeContent content, string name, bool allowsMacros, bool ignoreCase, Action<string>? warn = null)
    {
        var file = new AttributeFile(UntrustedText.Neutralize(name), allowsMacros, ignoreCase, warn);
        file.ReadLines(content);
        file._assignments.Clear();
        return file;
    }

    private void ReadLines(AttributeContent content)
    {
        if (content.Bytes.Length >= MaxLength)
        {
            _warn?.Invoke($"The attributes file '{_name}' is ignored, because it is too large.");
            return;
        }

        var rest = content.Bytes.Span;
        if (!content.IsObject && rest.StartsWith("\uFEFF"u8))
        {
            rest = rest[3..];
        }
        else if (content.IsObject && rest.IndexOf((byte)0) is >= 0 and var end)
        {
            rest = rest[..end];
        }

        for (var number = 1; !rest.IsEmpty; number++)
        {
            var length = rest.IndexOf((byte)'\n');
            var line = length < 0 ? rest : rest[..length];
            rest = length < 0 ? [] : rest[(length + 1)..];
            ReadLine(CutAtNull(line), number);
        }
    }

    private void ReadLine(ReadOnlySpan<byte> line, int number)
    {
        var text = SkipBlanks(line);
        if (text.IsEmpty || text[0] == '#')
        {
            return;
        }

        if (line.Length >= MaxLineLength)
        {
            Warn(number, "it is too long");
            return;
        }

        if (text[0] != '"' || !TryUnquote(text, out var pattern, out var states))
        {
            var length = FindBlank(text);
            pattern = text[..length];
            states = text[length..];
        }

        // A quoted pattern can contain a null byte, that ends it.
        pattern = CutAtNull(pattern);
        if (pattern.Length > MacroPrefix.Length && pattern.StartsWith(MacroPrefix))
        {
            ReadMacro(pattern, states, number);
            return;
        }

        if (ReadAssignments(SkipBlanks(states)) is not { } assignments)
        {
            Warn(number, "an attribute has an invalid name");
            return;
        }

        var parsed = new PathPattern(pattern.ToArray(), _ignoreCase);
        if (pattern.StartsWith("!"u8))
        {
            Warn(number, "negative patterns are not allowed. Use '\\!' for a name that starts with an exclamation mark");
        }
        else if (!parsed.IsDirectoryOnly && assignments.Length > 0)
        {
            // Only files have attributes.
            _rules.Add(new AttributeRule(parsed, assignments));
        }
    }

    private void ReadMacro(ReadOnlySpan<byte> pattern, ReadOnlySpan<byte> states, int number)
    {
        if (!_allowsMacros)
        {
            Warn(number, "a macro can only be defined at the root");
            return;
        }

        var name = SkipBlanks(pattern[MacroPrefix.Length..]);
        name = name[..FindBlank(name)];
        if (!IsValidName(name) || ReadAssignments(SkipBlanks(states)) is not { } assignments)
        {
            Warn(number, "an attribute has an invalid name");
            return;
        }

        _macros[Encoding.ASCII.GetString(name)] = assignments;
    }

    /// <summary>Reads the attributes of a line, or returns null if one of them is invalid.</summary>
    private AttributeAssignment[]? ReadAssignments(ReadOnlySpan<byte> text)
    {
        var key = Encoding.Latin1.GetString(text);
        if (_assignments.TryGetValue(key, out var known))
        {
            return known;
        }

        var assignments = new List<AttributeAssignment>();
        while (!text.IsEmpty)
        {
            var length = FindBlank(text);
            if (ReadAssignment(text[..length]) is not { } assignment)
            {
                _assignments.Add(key, null);
                return null;
            }

            assignments.Add(assignment);
            text = SkipBlanks(text[length..]);
        }

        AttributeAssignment[] result = [.. assignments];
        _assignments.Add(key, result);
        return result;
    }

    private static AttributeAssignment? ReadAssignment(ReadOnlySpan<byte> text)
    {
        var equals = text.IndexOf((byte)'=');
        var name = equals < 0 ? text : text[..equals];

        // After a prefix, a value is ignored.
        AttributeValue value;
        if (text[0] is (byte)'-' or (byte)'!')
        {
            value = new AttributeValue(text[0] == '-' ? AttributeState.Unset : AttributeState.Unspecified);
            name = name.IsEmpty ? name : name[1..];
        }
        else
        {
            value = equals < 0
                ? new AttributeValue(AttributeState.Set)
                : new AttributeValue(AttributeState.Value, Encoding.UTF8.GetString(text[(equals + 1)..]));
        }

        return IsValidName(name) ? new AttributeAssignment(Encoding.ASCII.GetString(name), value) : null;
    }

    /// <summary>Whether an attribute can have this name. Git reserves those that start with "builtin_".</summary>
    private static bool IsValidName(ReadOnlySpan<byte> name) =>
        !name.IsEmpty && name[0] != '-' && !name.ContainsAnyExcept(NameBytes) && !name.StartsWith("builtin_"u8);

    /// <summary>Reads a text quoted like in C.</summary>
    private static bool TryUnquote(ReadOnlySpan<byte> text, out ReadOnlySpan<byte> value, out ReadOnlySpan<byte> rest)
    {
        value = rest = default;
        var result = new byte[text.Length];
        var length = 0;
        for (var i = 1; i < text.Length; i++)
        {
            if (text[i] == '"')
            {
                value = result.AsSpan(0, length);
                rest = text[(i + 1)..];
                return true;
            }

            if (text[i] != '\\')
            {
                result[length++] = text[i];
                continue;
            }

            if (++i == text.Length)
            {
                return false;
            }

            if (text[i] is >= (byte)'0' and <= (byte)'3')
            {
                if (i + 2 >= text.Length || text[i + 1] is < (byte)'0' or > (byte)'7' || text[i + 2] is < (byte)'0' or > (byte)'7')
                {
                    return false;
                }

                result[length++] = (byte)(((text[i] - '0') << 6) | ((text[i + 1] - '0') << 3) | (text[i + 2] - '0'));
                i += 2;
                continue;
            }

            int escaped = text[i] switch
            {
                (byte)'a' => '\a',
                (byte)'b' => '\b',
                (byte)'t' => '\t',
                (byte)'n' => '\n',
                (byte)'v' => '\v',
                (byte)'f' => '\f',
                (byte)'r' => '\r',
                (byte)'\\' => '\\',
                (byte)'"' => '"',
                _ => -1,
            };
            if (escaped < 0)
            {
                return false;
            }

            result[length++] = (byte)escaped;
        }

        return false;
    }

    private static ReadOnlySpan<byte> SkipBlanks(ReadOnlySpan<byte> text) =>
        text.IndexOfAnyExcept(Blanks) is >= 0 and var start ? text[start..] : [];

    private static int FindBlank(ReadOnlySpan<byte> text) => text.IndexOfAny(Blanks) is >= 0 and var end ? end : text.Length;

    private static ReadOnlySpan<byte> CutAtNull(ReadOnlySpan<byte> text) => text.IndexOf((byte)0) is >= 0 and var end ? text[..end] : text;

    private void Warn(int number, string reason)
    {
        if (_warningCount < MaxWarnings)
        {
            _warn?.Invoke($"Line {number} of '{_name}' is ignored: {reason}.");
        }
        else if (_warningCount == MaxWarnings)
        {
            _warn?.Invoke($"Other lines of '{_name}' are ignored.");
        }

        _warningCount = Math.Min(_warningCount, MaxWarnings) + 1;
    }
}
