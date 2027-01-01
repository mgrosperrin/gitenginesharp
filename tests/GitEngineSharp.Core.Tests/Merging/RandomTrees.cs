using System.Text;
using GitEngineSharp.Core.Tests.Diff;

namespace GitEngineSharp.Core.Tests.Merging;

/// <summary>Trees and changes drawn at random, always the same for a given seed. There are few different paths, so that changes meet.</summary>
internal sealed class RandomTrees(int seed)
{
    private static readonly string[] _directories = ["", "", "a/", "a/b/", "c/", "d/e/", "f/"];
    private static readonly string[] _names = ["f", "g", "h", "i", "j", "a", "c", "b"];

    private static readonly string[] _wideDirectories = ["", "src/", "src/core/", "src/core/io/", "src/web/", "docs/", "tests/", "tests/core/", "lib/a/", "lib/b/"];
    private static readonly string[] _wideNames = ["readme", "index", "build", "main", "util", .. Enumerable.Range(0, 25).Select(i => $"file{i}")];

    private readonly Random _random = new(seed);
    private int _number;

    /// <summary>How often special files are drawn: links, submodules, binary and empty ones.</summary>
    public int SpecialFiles { get; init; } = 10;

    /// <summary>Whether there are more files, whose names are often unique, but not always.</summary>
    public bool IsWide { get; init; }

    public Dictionary<string, TestFile> Create()
    {
        var files = new Dictionary<string, TestFile>();
        for (var i = _random.Next(1, IsWide ? 40 : 12); i > 0; i--)
        {
            Add(files, CreatePath(), CreateFile());
        }

        return files;
    }

    /// <summary>Makes some changes of any kind.</summary>
    public Dictionary<string, TestFile> Change(IReadOnlyDictionary<string, TestFile> original, int maxChanges = 6)
    {
        var files = original.ToDictionary();
        for (var i = _random.Next(1, maxChanges + 1); i > 0; i--)
        {
            var path = files.Count == 0 ? null : files.Keys.Order(StringComparer.Ordinal).ElementAt(_random.Next(files.Count));
            switch (_random.Next(12))
            {
                case 0:
                    Add(files, CreatePath(), CreateFile());
                    break;
                case 1 when path is not null:
                    files.Remove(path);
                    break;
                case 2 or 3 when path is not null:
                    files.Remove(path, out var moved);
                    Add(files, _random.Next(3) == 0 ? CreateDirectory() + path.Split('/')[^1] : CreatePath(), _random.Next(2) == 0 ? moved! : Edit(moved!));
                    break;
                case 4 or 5 when path is not null && path.Contains('/', StringComparison.Ordinal):
                    MoveDirectory(files, path[..(path.LastIndexOf('/') + 1)]);
                    break;
                case 6 when path is not null:
                    files[path] = CreateFile();
                    break;
                case 7 when path is not null:
                    // A directory takes the place of a file.
                    files.Remove(path, out var inner);
                    Add(files, path + "/" + _names[_random.Next(3)], inner!);
                    break;
                default:
                    if (path is not null)
                    {
                        files[path] = Edit(files[path]);
                    }

                    break;
            }
        }

        return files;
    }

    private void MoveDirectory(Dictionary<string, TestFile> files, string directory)
    {
        var target = CreateDirectory();
        foreach (var (path, file) in files.Where(f => f.Key.StartsWith(directory, StringComparison.Ordinal)).ToList())
        {
            if (_random.Next(6) > 0)
            {
                files.Remove(path);
                Add(files, target + path[directory.Length..], _random.Next(3) > 0 ? file : Edit(file));
            }
        }
    }

    /// <summary>Adds a file. What prevents it is removed: a directory of the same name, or a file that has the name of a directory.</summary>
    private static void Add(Dictionary<string, TestFile> files, string path, TestFile file)
    {
        foreach (var other in files.Keys.ToList())
        {
            if (other.StartsWith(path + "/", StringComparison.Ordinal) || path.StartsWith(other + "/", StringComparison.Ordinal))
            {
                files.Remove(other);
            }
        }

        files[path] = file;
    }

    private string CreateDirectory() => Pick(IsWide ? _wideDirectories : _directories);

    private string Pick(string[] values) => values[_random.Next(values.Length)];

    private string CreatePath() => CreateDirectory() + Pick(IsWide ? _wideNames : _names);

    private TestFile CreateFile()
    {
        var text = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Range(0, _random.Next(1, 12)).Select(_ => CreateLine())));
        return _random.Next(100) >= SpecialFiles ? new TestFile("100644", text) : _random.Next(5) switch
        {
            0 => new TestFile("120000", Encoding.ASCII.GetBytes($"target{_random.Next(3)}")),
            1 => new TestFile("160000", Encoding.ASCII.GetBytes(new string((char)('1' + _random.Next(3)), 40))),
            2 => new TestFile("100755", text),
            3 => new TestFile("100644", [.. text, .. "\0\n"u8]),
            _ => new TestFile("100644", []),
        };
    }

    private string CreateLine() => _random.Next(8) == 0 ? "}\n" : $"line {_number++}\n";

    private TestFile Edit(TestFile file)
    {
        if (file.Mode is "120000" or "160000")
        {
            return CreateFile();
        }

        var lines = Encoding.ASCII.GetString(file.Content).Split('\n')[..^1].Select(l => l + "\n").ToList();
        for (var i = _random.Next(1, 3); i > 0; i--)
        {
            var index = _random.Next(lines.Count + 1);
            if (_random.Next(2) == 0 && index < lines.Count)
            {
                lines[index] = CreateLine();
            }
            else
            {
                lines.Insert(index, CreateLine());
            }
        }

        var content = Encoding.ASCII.GetBytes(string.Concat(lines));
        return new TestFile(_random.Next(100) < SpecialFiles ? "100755" : file.Mode, content);
    }
}
