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
