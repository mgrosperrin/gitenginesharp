using GitEngineSharp.Core.Tests.Staging;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.WorkingTree;

/// <summary>Compares the status with that of Git after random operations.</summary>
public sealed class StatusRandomTests
{
    // Elsewhere than on Linux, "b" and "B" are usually the same file.
    private static readonly string[] Names = ["a", "b", "a-b", "a.txt", OperatingSystem.IsLinux() ? "B" : "c", "dir", "sub", "x.log", "\u00e9"];
    private static readonly string[] Contents = ["", "one\n", "two\n", "a\r\nb\r\n", "a\nb\n", "a\r\nb\n", "\0\r\n", "longer content\n", "$Id: 123 $\n"];
    private static readonly string[] IgnoreRules = ["*.log", "dir/", "/a", "!x.log", "b", "sub/*", "a*/"];
    private static readonly string[] AttributeRules =
        ["* text=auto", "*.txt text", "*.txt eol=crlf", "a* -text", "b ident", "* text=auto eol=crlf", "dir/** text"];

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void Status_is_that_of_Git(int seed)
    {
        using var git = StatusSample.Create(seed % 2 == 0 ? GitHashAlgorithm.Sha256 : GitHashAlgorithm.Sha1);
        var random = new Random(seed);
        var time = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        // Links lead to files that have the same names as the tracked ones.
        var outside = Directory.CreateDirectory(Path.Join(git.Root, "outside")).FullName;
        File.WriteAllText(Path.Join(outside, "a"), "one\n");
        File.WriteAllText(Path.Join(outside, "b"), "two\n");
        if (seed == 3)
        {
            git.Git("config", "core.autocrlf", "true");
            git.Git("config", "core.safecrlf", "false");
        }

        if (seed == 4)
        {
            git.Git("config", "core.fileMode", "false");
        }

        if (seed == 5 && !OperatingSystem.IsWindows())
        {
            git.Git("config", "core.symlinks", "false");
        }

        for (var step = 0; step < 25; step++)
        {
            for (var i = random.Next(1, 6); i > 0; i--)
            {
                ChangeFile();
            }

            ChangeIndex();
            RepairIndex();
            var options = new GitStatusOptions
            {
                UntrackedFiles = (GitUntrackedFilesMode)random.Next(3),
                IgnoredFiles = (GitIgnoredFilesMode)random.Next(3),
                UpdatesIndex = random.Next(3) == 0,
            };
            var before = git.Git("ls-files", "-s", "-v");

            // Git runs last: what was recorded in the index must not hide anything from it.
            git.CheckStatus(options.UntrackedFiles == GitUntrackedFilesMode.None ? options with { IgnoredFiles = GitIgnoredFilesMode.None } : options);
            Assert.Equal(before, git.Git("ls-files", "-s", "-v"));
        }

        string GetPath() => string.Join('/', Enumerable.Range(0, random.Next(1, 4)).Select(_ => Pick(Names)));

        T Pick<T>(T[] values) => values[random.Next(values.Length)];

        void ChangeFile()
        {
            var path = Path.Join(git.Path, GetPath());
            switch (random.Next(12))
            {
                case 0:
                    Delete(path);
                    break;
                case 1 when !OperatingSystem.IsWindows() && Prepare(path):
                    // No loop: Git would only print a warning, and show the files that are behind it as unchanged.
                    File.CreateSymbolicLink(path, Pick([outside, "missing", "two\n"]));
                    break;
                case 2 when File.Exists(path) && new FileInfo(path).LinkTarget is null:
                    // The content does not change.
                    File.SetLastWriteTimeUtc(path, time = time.AddMinutes(1));
                    break;
                case 3 when !OperatingSystem.IsWindows() && File.Exists(path) && new FileInfo(path).LinkTarget is null:
                    File.SetUnixFileMode(path, File.GetUnixFileMode(path) ^ UnixFileMode.UserExecute);
                    break;
                case 4 when random.Next(3) == 0:
                    File.WriteAllText(Path.Join(random.Next(2) == 0 ? git.Path : CreateDirectory(path), ".gitignore"), Pick(IgnoreRules) + "\n" + Pick(IgnoreRules) + "\n");
                    break;
                case 5 when random.Next(3) == 0:
                    File.WriteAllText(Path.Join(git.Path, ".gitattributes"), Pick(AttributeRules) + "\n" + Pick(AttributeRules) + "\n");
                    break;
                case 6:
                    CreateDirectory(path);
                    break;
                default:
                    if (Prepare(path))
                    {
                        File.WriteAllText(path, Pick(Contents));
                    }

                    break;
            }
        }

        void ChangeIndex()
        {
            var path = GetPath();
            switch (random.Next(10))
            {
                case 0:
                    git.TryRun("add", "-A");
                    git.TryRun("commit", "-q", "-m", "m");
                    break;
                case 1 or 2:
                    git.TryRun("add", "-A", "-f", "--", path);
                    break;
                case 3:
                    git.TryRun("rm", "-r", "-q", "--cached", "--", path);
                    break;
                case 4:
                    git.TryRun("add", "-N", "--", path);
                    break;
                case 5:
                    git.TryRun("update-index", Pick(["--assume-unchanged", "--no-assume-unchanged", "--skip-worktree", "--no-skip-worktree"]), "--", path);
                    break;
                case 6:
                    git.TryRun("commit", "-q", "-m", "m");
                    break;
                case 7:
                    git.TryRun("checkout", "-q", "-f", "HEAD", "--", ".");
                    break;
                case 8:
                    AddConflict(path);
                    break;
                default:
                    git.TryRun("add", "-A");
                    break;
            }
        }

        // Old versions of Git can add a file without removing the one that has the name of its directory, which this library refuses.
        void RepairIndex()
        {
            var files = git.Git("-c", "core.quotePath=false", "ls-files").Split('\n').ToHashSet();
            foreach (var file in files.Where(f => files.Any(o => o.StartsWith(f + "/", StringComparison.Ordinal))))
            {
                git.Git("update-index", "--force-remove", "--", file);
            }
        }

        void AddConflict(string path)
        {
            var id = git.GitWithInput("x"u8, "hash-object", "-w", "--stdin");
            var stages = random.Next(1, 8);
            var lines = Enumerable.Range(1, 3).Where(s => (stages & (1 << (s - 1))) != 0).Select(s => $"{Pick(["100644", "100755"])} {id} {s}\t{path}\n");
            git.TryRun("rm", "-r", "-q", "--cached", "--", path);
            if (path.IndexOf('/', StringComparison.Ordinal) is > 0 and var slash)
            {
                git.TryRun("rm", "-q", "--cached", "--", path[..slash]);
            }

            git.GitWithInput(System.Text.Encoding.UTF8.GetBytes(string.Concat(lines)), "update-index", "--index-info");
        }

        // Replaces what is in the way: a directory by a file, and a parent file by a directory.
        bool Prepare(string path)
        {
            CreateDirectory(Path.GetDirectoryName(path)!);
            Delete(path);
            return true;
        }

        string CreateDirectory(string path)
        {
            for (var parent = path; parent.Length > git.Path.Length; parent = Path.GetDirectoryName(parent)!)
            {
                if (File.Exists(parent) || new FileInfo(parent).LinkTarget is not null)
                {
                    Delete(parent);
                }
            }

            Directory.CreateDirectory(path);
            return path;
        }

        void Delete(string path)
        {
            if (Directory.Exists(path) && new FileInfo(path).LinkTarget is null)
            {
                Directory.Delete(path, recursive: true);
            }
            else if (Directory.Exists(Path.GetDirectoryName(path)))
            {
                File.Delete(path);
            }
        }
    }
}
