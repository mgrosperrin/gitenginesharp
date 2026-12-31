namespace GitEngineSharp.Core.Tests.Diff;

/// <summary>Contents and edits drawn at random, always the same for a given seed.</summary>
internal sealed class RandomText(int seed)
{
    private static readonly string[] _whitespace = [" ", "\t", "\r", " \r", "  "];

    private readonly Random _random = new(seed);

    /// <summary>Lines from a small alphabet, with edits of all sizes. Many places are equivalent. Any end of file is possible.</summary>
    public (byte[] Old, byte[] New) CreateLetters()
    {
        var letters = _random.Next(2, 20);
        var old = Enumerable.Range(0, _random.Next(50)).Select(_ => CreateLetter()).ToList();
        var @new = Edit(old, _random.Next(6), CreateLetter);
        return (Join(old, _random.Next(4) > 0), Join(@new, _random.Next(4) > 0));

        // With a carriage return, or a byte that is never valid in UTF-8.
        string CreateLetter() => (char)('a' + _random.Next(letters)) + _random.Next(12) switch { 0 => "\r", 1 => "\xff", _ => "" };
    }

    /// <summary>Text that looks like source code, in which blocks are added, copied, removed and changed.</summary>
    public (byte[] Old, byte[] New) CreateCode()
    {
        var old = new List<string>();
        for (var i = _random.Next(3, 12); i > 0; i--)
        {
            AddFunction(old);
        }

        var @new = old.ToList();
        for (var i = _random.Next(1, 4); i > 0; i--)
        {
            var starts = Enumerable.Range(0, @new.Count).Where(j => @new[j].EndsWith('{')).ToList();
            var start = starts.Count == 0 ? 0 : starts[_random.Next(starts.Count)];
            var close = new string(' ', starts.Count == 0 ? 0 : @new[start].Length - @new[start].TrimStart().Length) + "}";

            // A previous edit may have removed the closing brace: the block then goes to the end.
            var closeIndex = @new.IndexOf(close, start);
            var end = starts.Count == 0 ? 0 : closeIndex < 0 ? @new.Count : closeIndex + 1;
            switch (_random.Next(5))
            {
                case 0:
                    @new.RemoveRange(start, end - start);
                    break;
                case 1:
                    @new.InsertRange(end, @new.GetRange(start, end - start));
                    break;
                case 2:
                    var function = new List<string>();
                    AddFunction(function);
                    @new.InsertRange(starts.Count == 0 ? 0 : @new.FindLastIndex(start, line => line.StartsWith('f')), function);
                    break;
                default:
                    @new = Edit(@new, 1, () => $"    line{_random.Next(1000)};");
                    break;
            }
        }

        return (Join(old, true), Join(@new, true));
    }

    /// <summary>Lines that differ mostly by their whitespace.</summary>
    public (byte[] Old, byte[] New) CreateWhitespace()
    {
        var old = new List<string>();
        var @new = new List<string>();
        for (var i = _random.Next(1, 30); i > 0; i--)
        {
            var line = _random.Next(5) == 0 ? "" : $"a{_random.Next(9)} b{_random.Next(9)}";
            old.Add(line);
            @new.Add(_random.Next(5) == 0 ? line.Insert(_random.Next(line.Length + 1), _whitespace[_random.Next(_whitespace.Length)]) : line);
        }

        return (Join(old, _random.Next(4) > 0), Join(Edit(@new, _random.Next(2), () => $"new{_random.Next(9)}"), _random.Next(4) > 0));
    }

    /// <summary>A content and two edited versions, sometimes one from the other. Many places are equivalent.</summary>
    public (byte[] Base, byte[] Ours, byte[] Theirs) CreateMergeOfLetters(bool endsWithLineFeed = false)
    {
        var letters = _random.Next(2, 20);
        return CreateMerge(30, 5, endsWithLineFeed, () => $"{(char)('a' + _random.Next(letters))}");
    }

    /// <summary>A content and two edited versions, in which only a line kept from another version is the same as another one.</summary>
    public (byte[] Base, byte[] Ours, byte[] Theirs) CreateMergeOfUniqueLines(string lineEnd = "", bool endsWithLineFeed = false)
    {
        var number = 0;
        return CreateMerge(15, 3, endsWithLineFeed, () => $"line{number++}{lineEnd}");
    }

    /// <summary>A content and two versions whose changes are mostly of whitespace.</summary>
    public (byte[] Base, byte[] Ours, byte[] Theirs) CreateMergeOfWhitespace()
    {
        var number = 0;
        var lines = Enumerable.Range(0, _random.Next(1, 20)).Select(_ => CreateLine()).ToList();
        return (Join(lines, true), CreateVersion(), CreateVersion());

        string CreateLine() => $"a b{number++}";

        byte[] CreateVersion() => Join(
            Edit(
                [.. lines.Select(l => _random.Next(4) == 0 ? l.Insert(_random.Next(l.Length + 1), _whitespace[_random.Next(_whitespace.Length)]) : l)],
                _random.Next(3),
                CreateLine),
            true);
    }

    public byte[] CreateLines(int count, int differentLines) =>
        Join([.. Enumerable.Range(0, count).Select(_ => $"{_random.Next(differentLines)}")], true);

    public byte[] Shuffle(int count)
    {
        var lines = Enumerable.Range(0, count).Select(i => $"{i}").ToArray();
        _random.Shuffle(lines);
        return Join(lines, true);
    }

    private static byte[] Join(IReadOnlyCollection<string> lines, bool endsWithLineFeed) =>
        DiffCorpus.Latin1(string.Join('\n', lines) + (endsWithLineFeed && lines.Count > 0 ? "\n" : ""));

    private (byte[] Base, byte[] Ours, byte[] Theirs) CreateMerge(
        int maxLines, int maxEdits, bool endsWithLineFeed, Func<string> createLine)
    {
        var lines = Enumerable.Range(0, _random.Next(maxLines)).Select(_ => createLine()).ToList();
        var ours = Edit(lines, _random.Next(maxEdits), createLine);
        var theirs = Edit(_random.Next(3) == 0 ? ours : lines, _random.Next(maxEdits), createLine);
        return (Finish(lines), Finish(ours), Finish(theirs));

        byte[] Finish(List<string> version) => Join(version, endsWithLineFeed || _random.Next(4) > 0);
    }

    private void AddFunction(List<string> lines)
    {
        lines.Add($"function f{_random.Next(1000)}() {{");
        for (var i = _random.Next(1, 4); i > 0; i--)
        {
            lines.Add($"    line{_random.Next(20)};");
            if (_random.Next(3) == 0)
            {
                lines.AddRange([$"    if (x{_random.Next(5)}) {{", $"        line{_random.Next(5)};", "    }"]);
            }
        }

        lines.AddRange(["}", ""]);
    }

    private List<string> Edit(List<string> lines, int count, Func<string> createLine)
    {
        var result = lines.ToList();
        for (; count > 0; count--)
        {
            var start = _random.Next(result.Count + 1);
            result.RemoveRange(start, _random.Next(Math.Min(4, result.Count - start) + 1));
            result.InsertRange(start, Enumerable.Range(0, _random.Next(4)).Select(_ => createLine()));
        }

        return result;
    }
}
