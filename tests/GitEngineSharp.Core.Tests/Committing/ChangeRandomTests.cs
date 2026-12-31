using System.Text;

namespace GitEngineSharp.Core.Tests.Committing;

/// <summary>Compares with Git random sequences of additions, removals and commits.</summary>
public sealed class ChangeRandomTests
{
    // Elsewhere than on Linux, "b" and "B" are usually the same file.
    private static readonly string[] Names = ["a", "b", "a-b", "a.txt", OperatingSystem.IsLinux() ? "B" : "c", "dir", "x.log", "\u00e9", "*"];
    private static readonly string[] Contents = ["", "one\n", "two\n", "a\r\nb\r\n", "a\nb\n", "a\r\nb\n", "\0\r\n", "longer content\n", "$Id: 123 $\n"];
    private static readonly string[] IgnoreRules = ["*.log", "dir/", "/a", "!x.log", "b", "dir/*", "a*/"];
    private static readonly string[] AttributeRules =
        ["* text=auto", "*.txt text", "*.txt eol=crlf", "a* -text", "b ident", "* text=auto eol=crlf", "dir/** text"];

    private static readonly string[] Messages =
        ["one", "one\n\ntwo\n", "\n\n  first \t\r\n\n\n\n# second\n\n", "", " \n\n", "Signed-off-by: A <a@x>\n", "#only\n", "a  b\tc", "\u00e9\u0001"];

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public async Task Result_is_that_of_Git(int seed)
    {
        using var twin = new TwinRepositories(seed % 2 == 0 ? GitHashAlgorithm.Sha256 : GitHashAlgorithm.Sha1);
        var random = new Random(seed);
        var names = OperatingSystem.IsWindows() ? Names[..^1] : Names;
        foreach (var (key, value) in new[]
        {
            ("core.autocrlf", seed == 3 ? "true" : null), ("core.safecrlf", seed == 3 ? "true" : null), ("core.fileMode", seed == 4 ? "false" : null),
            ("commit.cleanup", seed switch { 1 => "strip", 2 => "verbatim", _ => null }),
        })
        {
            if (value is not null)
            {
                twin.Configure(key, value);
            }
        }

        // They do not change afterwards: whether Git then looks at the files again depends on the time that has elapsed.
        twin.Write(".gitattributes", $"{Pick(AttributeRules)}\n{Pick(AttributeRules)}\n");
        var accepted = 0;
        for (var step = 0; step < 40; step++)
        {
            for (var i = random.Next(1, 5); i > 0; i--)
            {
                ChangeFile();
            }

            accepted += await ChangeIndexAsync() ? 1 : 0;
        }

        Assert.InRange(accepted, 5, 39);
        Assert.Empty(twin.Mine.GetFsckErrors());
        twin.Mine.Git("fsck", "--strict");

        string GetPath() => string.Join('/', Enumerable.Range(0, random.Next(1, 4)).Select(_ => Pick(names)));

        T Pick<T>(T[] values) => values[random.Next(values.Length)];

        async Task<bool> ChangeIndexAsync()
        {
            string[] paths = [.. Enumerable.Range(0, random.Next(1, 3)).Select(_ => GetPath())];
            switch (random.Next(12))
            {
                case 0 or 1:
                    return await twin.AddAsync(random.Next(3) == 0 ? new GitAddOptions { IncludesIgnoredFiles = true } : null);
                case 2 or 3 or 4:
                    return await twin.AddAsync(random.Next(2) == 0 ? new GitAddOptions { IncludesIgnoredFiles = true } : null, paths[0]);
                case 5 or 6 or 7:
                    // Git only reports that it cannot delete a file if it has not deleted another one before.
                    if (twin.Mine.Git("-c", "core.quotePath=false", "ls-files").Split('\n').Any(f => IsDirectory(Path.Join(twin.Mine.Path, f))))
                    {
                        return false;
                    }

                    return await twin.RemoveAsync(new GitRemoveOptions { KeepsFiles = random.Next(2) == 0, LosesChanges = random.Next(3) == 0 }, paths);
                case 8:
                    AddConflict(paths[0]);
                    return true;
                case 9:
                    twin.Git("add", "-N", "--", $":(literal){paths[0]}");
                    return true;
                default:
                    return await twin.CommitAsync(
                        Pick(Messages), new GitCommitOptions { Amends = random.Next(4) == 0, AllowsEmpty = random.Next(4) == 0 });
            }
        }

        void AddConflict(string path)
        {
            var stages = random.Next(1, 8);
            var modes = Enumerable.Range(0, 4).Select(_ => Pick(["100644", "100755"])).ToList();
            twin.Git("rm", "-r", "-q", "--cached", "-f", "--", $":(literal){path}");
            foreach (var git in new[] { twin.Mine, twin.Theirs })
            {
                var id = git.GitWithInput("x"u8, "hash-object", "-w", "--stdin");
                var lines = Enumerable.Range(1, 3).Where(s => (stages & (1 << (s - 1))) != 0).Select(s => $"{modes[s]} {id} {s}\t{path}\n");
                foreach (var parent in GetParents(path))
                {
                    git.Git("update-index", "--force-remove", "--", parent);
                }

                git.GitWithInput(Encoding.UTF8.GetBytes(string.Concat(lines)), "update-index", "--index-info");
            }
        }

        void ChangeFile()
        {
            var path = GetPath();
            var (kind, rarity, content) = (random.Next(12), random.Next(3), Pick(Contents));
            var (ignore, target) = (Pick(IgnoreRules), Pick(["missing", "two\n", "."]));
            var isRoot = random.Next(2) == 0;
            foreach (var git in new[] { twin.Mine, twin.Theirs })
            {
                var file = Path.Join(git.Path, path);
                var isFile = File.Exists(file) && new FileInfo(file).LinkTarget is null;
                switch (kind)
                {
                    case 0 or 1:
                        Delete(file);
                        break;
                    case 2 when !OperatingSystem.IsWindows():
                        Prepare(git.Path, file);
                        File.CreateSymbolicLink(file, target);
                        break;
                    case 3 when !OperatingSystem.IsWindows() && isFile:
                        File.SetUnixFileMode(file, File.GetUnixFileMode(file) ^ UnixFileMode.UserExecute);
                        break;
                    case 4 when rarity == 0:
                        File.WriteAllText(Path.Join(isRoot ? git.Path : CreateDirectory(git.Path, file), ".gitignore"), ignore + "\n");
                        break;
                    case 6:
                        CreateDirectory(git.Path, file);
                        break;
                    default:
                        Prepare(git.Path, file);
                        File.WriteAllText(file, content);
                        break;
                }
            }
        }
    }

    private static IEnumerable<string> GetParents(string path)
    {
        for (var end = path.LastIndexOf('/'); end > 0; end = path.LastIndexOf('/'))
        {
            yield return path = path[..end];
        }
    }

    /// <summary>Makes room for a file, which can replace a directory or be in the place of its parent.</summary>
    private static void Prepare(string root, string path)
    {
        CreateDirectory(root, Path.GetDirectoryName(path)!);
        Delete(path);
    }

    private static string CreateDirectory(string root, string path)
    {
        for (var parent = path; parent.Length > root.Length; parent = Path.GetDirectoryName(parent)!)
        {
            if (File.Exists(parent) || new FileInfo(parent).LinkTarget is not null)
            {
                Delete(parent);
            }
        }

        Directory.CreateDirectory(path);
        return path;
    }

    private static bool IsDirectory(string path) => Directory.Exists(path) && new FileInfo(path).LinkTarget is null;

    private static void Delete(string path)
    {
        if (IsDirectory(path))
        {
            Directory.Delete(path, recursive: true);
        }
        else if (Directory.Exists(Path.GetDirectoryName(path)))
        {
            File.Delete(path);
        }
    }
}
