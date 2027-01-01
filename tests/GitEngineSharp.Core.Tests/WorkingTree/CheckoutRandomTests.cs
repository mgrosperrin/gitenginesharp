using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.WorkingTree;

/// <summary>Makes the same random operations with Git, on a copy of the repository, and compares everything.</summary>
public sealed class CheckoutRandomTests
{
    // Elsewhere than on Linux, "b" and "B" are usually the same file.
    private static readonly string[] Names = ["a", "b", "a-b", "a.txt", OperatingSystem.IsLinux() ? "B" : "c", "dir", "x.log"];
    private static readonly string[] Contents = ["", "one\n", "two\n", "a\r\nb\r\n", "a\nb\n", "a\r\nb\n", "\0\r\n", "$Id: 123 $\n", "$$Id$ $Id$\n"];
    private static readonly string[] IgnoreRules = ["*.log", "dir/", "/a", "!x.log", "b", "a*/"];
    private static readonly string[] AttributeRules = ["* text=auto", "*.txt text", "*.txt eol=crlf", "a* -text", "b ident", "a ident eol=crlf", "dir/** text"];

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public async Task Result_is_that_of_Git(int seed)
    {
        using var git = CheckoutSample.Create(seed % 2 == 0 ? GitHashAlgorithm.Sha256 : GitHashAlgorithm.Sha1);
        var random = new Random(seed);
        var outside = Directory.CreateDirectory(Path.Join(git.Root, "outside")).FullName;
        File.WriteAllText(Path.Join(outside, "a"), "one\n");
        if (seed == 3)
        {
            git.Git("config", "core.autocrlf", "true");
            git.Git("config", "core.safecrlf", "false");
        }

        if (seed == 4)
        {
            git.Git("config", "core.fileMode", "false");
        }

        if (seed == 5)
        {
            git.Git("config", "core.symlinks", "false");
        }

        for (var i = 0; i < 4; i++)
        {
            for (var j = 0; j < 5; j++)
            {
                ChangeFile();
            }

            git.Git("add", "-A");
            git.Git("commit", "-q", "--allow-empty", "-m", "m");
            git.Git("branch", $"b{i}");
        }

        git.Git("switch", "-q", "b0");
        var successes = 0;
        for (var step = 0; step < 20; step++)
        {
            for (var i = random.Next(4); i > 0; i--)
            {
                ChangeFile();
                ChangeIndex();
            }

            if (random.Next(4) == 0)
            {
                git.TryRun("reset", "-q", "--hard");
                git.TryRun("clean", "-q", "-f", "-d", "-x");
            }

            successes += await CheckOperation(step) ? 1 : 0;
        }

        Assert.InRange(successes, 5, 20);

        async Task<bool> CheckOperation(int step)
        {
            var twin = Path.Join(git.Root, $"twin{step}");
            CheckoutSample.Copy(git.Path, twin);
            using var repository = git.OpenRepository();
            var branch = $"b{random.Next(4)}";
            var commitId = git.Resolve(branch);
            var path = GetPath();
            var (arguments, operation) = random.Next(10) switch
            {
                0 or 1 or 2 => (new[] { "switch", branch }, (Func<Task>)(() => repository.SwitchAsync(branch, null, CheckoutSample.Token))),
                3 => (["switch", "-f", branch], () => repository.SwitchAsync(branch, new GitSwitchOptions { DiscardsChanges = true }, CheckoutSample.Token)),
                4 => (["switch", "--detach", commitId.ToString()], () => repository.SwitchToCommitAsync(commitId, cancellationToken: CheckoutSample.Token)),
                5 => (["switch", "-c", $"new{step}", commitId.ToString()],
                    () => repository.SwitchAsync($"new{step}", new GitSwitchOptions { CreatesBranch = true, StartPoint = commitId }, CheckoutSample.Token)),
                6 or 7 => Reset(),
                _ => Restore(),
            };

            var before = git.Describe();
            var files = $"{git.Git("ls-tree", "-r", "--name-only", "HEAD")}\n{git.Git("ls-tree", "-r", "--name-only", commitId.ToString())}".Split('\n').Distinct().ToList();
            var indexFiles = git.Git("ls-files", "-v").Split('\n').Select(f => (IsAssumed: f.StartsWith('h'), Path: f.Length > 2 ? f[2..] : "")).ToList();

            // In these two cases, Git can refuse what would lose nothing or, worse, delete the new files of a staged directory.
            var isUnclear = indexFiles.Exists(f => f.IsAssumed || files.Exists(h => IsInside(f.Path, h) || IsInside(h, f.Path)));
            var (exitCode, _) = git.TryRun(["-C", twin, .. arguments]);

            // What the user would lose. Git, too, does not care about the files that it ignores.
            var changes = git.Git("-c", "core.quotePath=false", "status", "--porcelain", "-uall", "--no-renames").Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(l => (Path: l[3..], Content: ReadFile(l[3..])))
                .Where(c => c.Content is not null)
                .ToList();
            var name = $"{step}: git {string.Join(' ', arguments)}";
            try
            {
                await operation();
                Assert.True(exitCode == 0 || isUnclear, name);
            }
            catch (GitException e) when (exitCode != 0 || isUnclear || IsReplacedByLink(e))
            {
                Assert.Equal(name + before, name + git.Describe());
                return false;
            }

            if (arguments[0] == "switch" && arguments[1] != "-f")
            {
                Assert.All(changes, c => Assert.Equal(c.Content, ReadFile(c.Path)));
            }

            var (expected, actual) = (git.Describe(twin), git.Describe());
            if (expected != actual && isUnclear)
            {
                return false;
            }

            Assert.Equal(name + expected, name + actual);
            return true;

            (string[], Func<Task>) Reset()
            {
                var mode = Pick([GitResetMode.Hard, GitResetMode.Hard, GitResetMode.Keep, GitResetMode.Mixed, GitResetMode.Soft]);
                return (["reset", $"--{mode.ToString().ToLowerInvariant()}", commitId.ToString()], () => repository.ResetAsync(commitId, mode, CheckoutSample.Token));
            }

            (string[], Func<Task>) Restore()
            {
                var selected = random.Next(3) == 0 ? "." : path;
                var options = new GitRestoreOptions
                {
                    SourceId = random.Next(2) == 0 ? commitId : null,
                    RestoresIndex = random.Next(2) == 0,
                };
                options = options with { RestoresFiles = !options.RestoresIndex || random.Next(2) == 0 };
                string[] all =
                [
                    "restore", .. options.SourceId is null ? Array.Empty<string>() : [$"--source={commitId}"],
                    .. options.RestoresIndex ? ["--staged"] : Array.Empty<string>(), .. options.RestoresFiles ? ["--worktree"] : Array.Empty<string>(),
                    "--", selected,
                ];
                return (all, () => repository.RestoreAsync([selected], options, CheckoutSample.Token));
            }
        }

        static bool IsInside(string path, string directory) => path.StartsWith(directory + "/", StringComparison.Ordinal);

        string? ReadFile(string path)
        {
            var file = new FileInfo(Path.Join(git.Path, path));
            return file.LinkTarget ?? (file.Exists ? Convert.ToHexString(File.ReadAllBytes(file.FullName)) : null);
        }

        // Git replaces a link by a directory without a word if the file is not behind the link.
        bool IsReplacedByLink(GitException error) =>
            error is GitCheckoutConflictException conflict
            && conflict.ModifiedFiles.Any(p => Path.GetDirectoryName(p.ToString()) is { Length: > 0 } parent && HasLink(parent));

        bool HasLink(string path) =>
            path.Length > 0 && (new FileInfo(Path.Join(git.Path, path)).LinkTarget is not null || HasLink(Path.GetDirectoryName(path)!));

        string GetPath() => string.Join('/', Enumerable.Range(0, random.Next(1, 4)).Select(_ => Pick(Names)));

        T Pick<T>(T[] values) => values[random.Next(values.Length)];

        void ChangeFile()
        {
            var path = Path.Join(git.Path, GetPath());
            switch (random.Next(12))
            {
                case 0 or 1:
                    Delete(path);
                    break;
                case 2 when !OperatingSystem.IsWindows() && seed != 5:
                    Prepare(path);
                    File.CreateSymbolicLink(path, Pick([outside, "missing", "two\n"]));
                    break;
                case 3 when !OperatingSystem.IsWindows() && File.Exists(path) && new FileInfo(path).LinkTarget is null:
                    File.SetUnixFileMode(path, File.GetUnixFileMode(path) ^ UnixFileMode.UserExecute);
                    break;
                case 4 when random.Next(3) == 0:
                    File.WriteAllText(Path.Join(git.Path, ".gitignore"), Pick(IgnoreRules) + "\n" + Pick(IgnoreRules) + "\n");
                    break;
                case 5 when random.Next(2) == 0:
                    File.WriteAllText(Path.Join(git.Path, ".gitattributes"), Pick(AttributeRules) + "\n" + Pick(AttributeRules) + "\n");
                    break;
                case 6:
                    Prepare(path);
                    Directory.CreateDirectory(path);
                    break;
                default:
                    Prepare(path);
                    File.WriteAllText(path, Pick(Contents));
                    break;
            }
        }

        void ChangeIndex()
        {
            var path = GetPath();
            switch (random.Next(8))
            {
                case 0 or 1:
                    git.TryRun("add", "-A", "-f", "--", path);
                    break;
                case 2:
                    git.TryRun("rm", "-r", "-q", "--cached", "--", path);
                    break;
                case 3:
                    git.TryRun("add", "-A");
                    break;
                case 4:
                    git.TryRun("update-index", "--assume-unchanged", "--", path);
                    break;
                default:
                    break;
            }
        }

        // Replaces what is in the way: a directory by nothing, and a parent file by a directory.
        void Prepare(string path)
        {
            for (var parent = Path.GetDirectoryName(path)!; parent.Length > git.Path.Length; parent = Path.GetDirectoryName(parent)!)
            {
                if (File.Exists(parent) || new FileInfo(parent).LinkTarget is not null)
                {
                    Delete(parent);
                }
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            Delete(path);
        }

        static void Delete(string path)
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
