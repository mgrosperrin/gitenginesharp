using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using GitEngineSharp.Ignoring;
using GitEngineSharp.Repositories;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.Ignoring;

public sealed class IgnoreDirectoryTests : IDisposable
{
    private static readonly Regex TextBeforeStars = new(@"^([^*?\[\\\n]*[^*?\[\\\n/])\*{2,}", RegexOptions.Multiline);

    private readonly TestRepository _git = new();

    public IgnoreDirectoryTests()
    {
        // Neither Git nor this library may read the files of the machine.
        _git.Environment["HOME"] = Path.Join(_git.Root, "home");
        _git.Environment["XDG_CONFIG_HOME"] = "";
        _git.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        _git.Environment["GIT_CONFIG_GLOBAL"] = Path.Join(_git.Root, "empty.config");
    }

    private string ExcludeFile => Path.Join(_git.Path, ".git", "info", "exclude");

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    public void Random_rules_give_the_same_result_as_Git(int seed, bool ignoreCase)
    {
        const int Rounds = 70;
        var random = new Random(seed);
        var directories = CreateTree(random);
        var userFile = Path.Join(_git.Root, "user-ignore");
        _git.Git("config", "core.excludesFile", userFile.Replace('\\', '/'));
        _git.Git("config", "core.ignoreCase", ignoreCase ? "true" : "false");
        var paths = directories.ToDictionary(directory => directory, directory => Directory
            .EnumerateFileSystemEntries(directory, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(directory, path).Replace('\\', '/'))
            .Where(path => !path.StartsWith(".git", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToList());
        var decisions = new HashSet<string>();
        for (var round = 0; round < Rounds; round++)
        {
            foreach (var directory in directories)
            {
                File.Delete(Path.Join(directory, ".gitignore"));
                if (random.Next(2) == 0)
                {
                    File.WriteAllBytes(Path.Join(directory, ".gitignore"), CreateRules(random, paths[directory]));
                }
            }

            File.WriteAllBytes(ExcludeFile, CreateRules(random, paths[_git.Path]));

            // "git check-ignore" fails if no rule applies.
            File.WriteAllBytes(userFile, [.. CreateRules(random, paths[_git.Path]), .. "\nfile\n"u8]);
            var rules = CompareWithGit($"seed {seed}, round {round}");
            decisions.UnionWith(rules.Values.Select(rule => $"{round}|{rule}"));
        }

        // Many different rules must have decided.
        Assert.InRange(decisions.Count, 1000, int.MaxValue);
    }

    [Theory]
    [InlineData("# comment\n\\#a\n\n   \n!\n/\n//\n", "#a", "# comment", "b")]
    [InlineData("\uFEFFa\nb", "a", "b", "c")]
    [InlineData("\uFEFF#a\nb\n\uFEFFc\n", "a", "b", "c")]
    [InlineData("a\r\nb \r\nc\r\r\nd\r", "a", "b", "c", "d")]
    [InlineData("a  \nb\\ \nc\\  \nd\\\\ \ne\t\nf \\\n", "a", "b", "b c", "c", "d", "e", "f")]
    [InlineData("a\0b\n\0c\nd \0\n", "a", "b", "c", "d")]
    [InlineData("*.o\n!a.o\n!b/\n\\!c\n", "a.o", "b.o", "d/a.o", "d/b.o", "!c", "c")]
    [InlineData("d\n!d/a\n!d/\n!e/a\ne/\n", "d/a", "e/a")]
    [InlineData("/*\n!/d\n/d/*\n!/d/e\n", "a", "d/a", "d/e/a", "f/a")]
    [InlineData("a/\nb\n", "a", "b", "d/a/c", "d/b/c")]
    [InlineData("d/a\n/b\nc/\n", "a", "b", "d/a", "e/d/a", "d/b", "e/c/a", "c")]
    [InlineData("**/a\nd/**\ne/**/b\n**/f/c\n**\n!**/b\n", "a", "b", "d/a", "d/e/b", "e/b", "e/d/f/b", "e/f/c", "f/c")]
    [InlineData("a/**/**/**/b\n**/**/c\nd[[:space:]]\n", "a/b", "a/d/e/b", "b", "c", "e/f/c", "d ", "d\v")]
    [InlineData("a**b\nd/a**b\n?***/c\n", "acb", "e/acb", "d/a/b", "d/acb", "d/e/c", "de/c")]
    [InlineData("[a-c].x\n[!a].y\n[[:upper:]]z\n?/q\nd[/]p\n[a\nr\\\n", "a.x", "d.x", "a.y", "b.y", "Az", "bz", "d/q", "dd/q", "d/p", "[a", "r")]
    [InlineData("ABC\n*.TXT\nD/A\nB*C\n\\E\n[F-G]\n[H]\n\\Éa\n", "abc", "a.txt", "d/a", "bxc", "e", "f", "h", "éa")]
    public void Syntax_is_the_same_as_in_Git(string content, params string[] files)
    {
        File.WriteAllText(Path.Join(_git.Path, ".gitignore"), content);
        foreach (var file in files)
        {
            Write(file, "");
        }

        // "git check-ignore" fails if no rule applies.
        Write("always", "");
        Write(".git/info/exclude", "always\n");
        foreach (var ignoreCase in new[] { "false", "true" })
        {
            _git.Git("config", "core.ignoreCase", ignoreCase);
            CompareWithGit($"ignore case: {ignoreCase}");
        }
    }

    [Fact]
    public void Nearest_file_takes_precedence()
    {
        Write("d/e/a", "");
        Write("home/.config/git/ignore", "a\n", isInTree: false);
        AssertRule(Path.Join(_git.Root, "home", ".config", "git", "ignore"), "a");

        _git.Environment["XDG_CONFIG_HOME"] = Path.Join(_git.Root, "xdg");
        AssertRule(null, null);
        Write("xdg/git/ignore", "#\n/d/e/a\n", isInTree: false);
        AssertRule(Path.Join(_git.Root, "xdg", "git", "ignore"), "/d/e/a", line: 2);

        // Relative to the working tree. An empty path replaces the default one.
        _git.Git("config", "core.excludesFile", "");
        AssertRule(null, null);
        _git.Git("config", "core.excludesFile", "d/rules");
        AssertRule(null, null);
        Write("d/rules", "d/e/*\n");
        AssertRule("d/rules", "d/e/*");

        Write(".git/info/exclude", "!a\n");
        AssertRule(ExcludeFile, "!a");
        Write(".gitignore", "e/*\nd/e/*\n");
        AssertRule(".gitignore", "d/e/*", line: 2);
        Write("d/.gitignore", "!e/a\n");
        AssertRule("d/.gitignore", "!e/a");
        Write("d/e/.gitignore", "/a\n");
        AssertRule("d/e/.gitignore", "/a");

        // The files of an ignored directory are not read.
        Write("d/.gitignore", "e/\n");
        AssertRule("d/.gitignore", "e/");
    }

    [Fact]
    public void Exclude_file_is_shared_by_the_worktrees()
    {
        _git.Git("commit", "-q", "--allow-empty", "-m", "m");
        _git.Git("worktree", "add", "-q", "../other");
        Write(".git/info/exclude", "a\n");
        Write(".git/worktrees/other/info/exclude", "b\n");
        var root = Open(Path.Join(_git.Root, "other"));
        Assert.Equal(ExcludeFile, root.Find("a", isDirectory: false)?.Source);
        Assert.Null(root.Find("b", isDirectory: false));
        Assert.Equal(1, _git.TryRun("-C", "../other", "check-ignore", "b").ExitCode);
    }

    [Fact]
    public void Symbolic_links_are_followed_only_outside_the_working_tree()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Write("rules", "a\nlink/\nb/\n");
        Write("a", "");
        File.CreateSymbolicLink(Path.Join(_git.Path, ".gitignore"), "rules");
        Directory.CreateSymbolicLink(Path.Join(_git.Path, "link"), _git.Root);
        Assert.Null(Open().Find("a", isDirectory: false));
        Assert.Equal(1, _git.TryRun("check-ignore", "a").ExitCode);

        File.Delete(ExcludeFile);
        File.CreateSymbolicLink(ExcludeFile, Path.Join(_git.Path, "rules"));
        CompareWithGit("links");
        Assert.NotNull(Open().Find("a", isDirectory: false));
    }

    [Fact]
    public async Task Special_files_do_not_block()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        CreatePipe(Path.Join(_git.Path, ".gitignore"));
        Directory.CreateDirectory(Path.Join(_git.Path, "d", ".gitignore"));
        _git.Git("config", "core.excludesFile", "/dev/null");
        var root = await RunAsync(() => Open());
        Assert.Null(root.Enter("d").Find("a", isDirectory: false));

        // These files are designated by the user: Git would wait, or fail for a directory.
        var pipe = Path.Join(_git.Root, "pipe");
        CreatePipe(pipe);
        foreach (var path in new[] { pipe, _git.Root })
        {
            _git.Git("config", "core.excludesFile", path);
            await RunAsync(() => Assert.Throws<IOException>(() => Open()));
        }

        static Task<T> RunAsync<T>(Func<T> function) =>
            Task.Run(function, TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    [Fact]
    public void Unreadable_file_is_an_error()
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
        {
            return;
        }

        Write(".gitignore", "a\n");
        File.SetUnixFileMode(Path.Join(_git.Path, ".gitignore"), UnixFileMode.None);
        Assert.Throws<UnauthorizedAccessException>(() => Open());
    }

    [Fact]
    public void Total_length_of_the_rules_is_limited()
    {
        var content = string.Concat(Enumerable.Repeat(new string('a', 1023) + "\n", 400));
        Write(".gitignore", content);
        Write("d/.gitignore", content);
        Write("d/e/.gitignore", content);
        Write("f/.gitignore", content);
        var root = Open();
        root.Enter("f");
        var directory = root.Enter("d");
        Assert.Throws<GitInvalidDataException>(() => directory.Enter("e"));
    }

    [Theory]
    [InlineData("a*")]
    [InlineData("**/")]
    [InlineData("*a\n")]
    [InlineData("[a]?*b\n")]
    [InlineData("a\n")]
    public void Hostile_file_takes_a_bounded_time(string part)
    {
        Write(".gitignore", string.Concat(Enumerable.Repeat(part, 1_000_000 / part.Length)) + "c");
        var time = Stopwatch.StartNew();
        Assert.Null(Open().Find(new string('a', 254) + "d", isDirectory: false));
        Assert.InRange(time.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(10));
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("a/b")]
    [InlineData("a\0")]
    public void Name_must_be_the_one_of_an_entry(string name)
    {
        var root = Open();
        Assert.Throws<ArgumentException>(() => root.Find(name, isDirectory: false));
        Assert.Throws<ArgumentException>(() => root.Enter(name));
    }

    [Fact]
    public void Names_are_not_necessarily_valid_text()
    {
        File.WriteAllBytes(Path.Join(_git.Path, ".gitignore"), [0xFF, (byte)'*', (byte)'\n', 0xE9, (byte)'\n']);
        var root = Open();
        Assert.Equal(1, root.Find(new GitPath(new byte[] { 0xFF, 0xFE }), isDirectory: false)?.Line);
        Assert.Equal(2, root.Find(new GitPath(new byte[] { 0xE9 }), isDirectory: false)?.Line);
        Assert.Null(root.Find(new GitPath(new byte[] { 0xFE }), isDirectory: false));

        // Its rules cannot be read.
        Assert.Throws<IOException>(() => root.Enter(new GitPath(new byte[] { 0xFE })));
    }

    public void Dispose() => _git.Dispose();

    private static void CreatePipe(string path)
    {
        using var process = Process.Start("mkfifo", path);
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    /// <summary>Creates lines of three kinds: names of the tree with a few changes, parts of patterns, and arbitrary characters.</summary>
    /// <param name="random">The source of random numbers.</param>
    /// <param name="paths">The paths that the rules should match, relative to their directory.</param>
    private static byte[] CreateRules(Random random, List<string> paths)
    {
        string[] parts =
        [
            "a", "b", "Ab", "A", "B", "c.d", "c d", ".o", "é", "x", "x", "file", "*", "*", "**", "***", "?", "[ab]", "[!a]", "[A-C]", "\\a", "\\B", "\\[",
            "[[:upper:]]", "[a", "-", ".gitignore", "\\",
        ];
        string[] characters = ["a", "b", "x", "*", "/", "!", "#", "\\", " ", " ", "\r", "\n", "\n", "\n", "\0", "\uFEFF", "[", "]", ".o", "?"];
        var text = new StringBuilder(random.Next(20) == 0 ? "\uFEFF" : "");
        if (random.Next(10) == 0)
        {
            for (var i = random.Next(40); i > 0; i--)
            {
                text.Append(characters[random.Next(characters.Length)]);
            }

            return Encode(text);
        }

        for (var i = random.Next(1, 7); i > 0; i--)
        {
            text.Append(random.Next(4) switch { 0 => "!", 1 => "/", _ => "" });
            if (paths.Count > 0 && random.Next(4) != 0)
            {
                text.Append(CreateSimilarPattern(random, paths[random.Next(paths.Count)]));
            }
            else
            {
                AppendParts();
            }

            text.Append(random.Next(12) switch { 0 or 1 => "/", 2 => " ", 3 => "\\ ", 4 => "\r", 5 => "  \r", _ => "" }).Append('\n');
        }

        return Encode(text);

        void AppendParts()
        {
            for (var j = random.Next(3); j >= 0; j--)
            {
                // A name in two parts is less often a wildcard that matches everything.
                text.Append(parts[random.Next(parts.Length)]);
                text.Append(random.Next(3) == 0 ? "" : parts[random.Next(parts.Length)]);
                text.Append(j == 0 ? "" : "/");
            }
        }

        // Before version 2.52, Git gives "**" a special meaning after a text without wildcards, as in "a**/b".
        static byte[] Encode(StringBuilder text) =>
            Encoding.UTF8.GetBytes(TextBeforeStars.Replace(text.ToString(), "$1*"));
    }

    private static string CreateSimilarPattern(Random random, string path)
    {
        // Often without the first directories, to apply in several places.
        var names = path.Split('/');
        names = names[(random.Next(2) == 0 ? 0 : random.Next(names.Length))..];
        return string.Join('/', names.Select(name => random.Next(8) switch
        {
            0 when names.Length > 1 => "*",
            1 when names.Length > 1 => "**",
            _ => string.Concat(name.Select(c => random.Next(12) switch
            {
                0 => "?",
                1 => $"[{c}-{c}x]",
                2 => $"\\{c}",
                3 => char.IsLower(c) ? char.ToUpperInvariant(c) : char.ToLowerInvariant(c),
                4 => $"*{c}",
                _ => (object)c,
            })),
        }));
    }

    /// <summary>Creates directories and files whose names differ by more than the case. Returns all the directories.</summary>
    private List<string> CreateTree(Random random)
    {
        string[] names = ["a", "b", "Ab", "c.d", "é", "c d", "x"];
        string[] files = ["a.o", "B.o", "aB.x", "[a", "#x", "!b", "-", "file", "x.O"];
        List<string> directories = [_git.Path];
        for (var i = 0; i < 45; i++)
        {
            // The first directories are chosen more often, to get some depth and some width.
            var directory = Path.Join(directories[random.Next(Math.Min(directories.Count, 20))], names[random.Next(names.Length)]);
            if (!Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
                directories.Add(directory);
            }
        }

        foreach (var directory in directories)
        {
            foreach (var file in files.Where(name => name == "file" || random.Next(2) == 0))
            {
                File.WriteAllBytes(Path.Join(directory, file), []);
            }
        }

        return directories;
    }

    private void Write(string path, string content, bool isInTree = true)
    {
        var file = Path.Join(isInTree ? _git.Path : _git.Root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
    }

    private IgnoreDirectory Open(string? path = null)
    {
        var environment = RepositoryEnvironment.Read(_git.Environment.GetValueOrDefault) with { IsOwned = _ => true };
        return IgnoreDirectory.Open(DiskRepository.Open(path ?? _git.Path, new GitRepositoryOptions(), environment));
    }

    /// <summary>Checks which rule decides for "d/e/a", according to this library and to Git.</summary>
    private void AssertRule(string? source, string? pattern, int line = 1)
    {
        var rule = Open().Enter("d").Enter("e").Find("a", isDirectory: false);
        Assert.Equal(source, rule?.Source);
        Assert.Equal(pattern, rule is null ? null : Encoding.UTF8.GetString(rule.Text));
        Assert.Equal(line, rule?.Line ?? 1);
        if (rule is null)
        {
            Assert.Equal(1, _git.TryRun("check-ignore", "--no-index", "d/e/a").ExitCode);
            return;
        }

        var output = _git.GitWithInput("d/e/a\0"u8, "check-ignore", "-v", "-z", "--stdin", "--no-index");
        Assert.Equal($"{ToGitSource(rule.Source)}\0{line}\0{pattern}\0d/e/a\0", output.Replace('\\', '/'));
    }

    private string ToGitSource(string source) => source == ExcludeFile ? ".git/info/exclude" : source.Replace('\\', '/');

    /// <summary>Compares all the entries of the working tree with three commands of Git, and returns their rules.</summary>
    private Dictionary<string, string> CompareWithGit(string context)
    {
        var walker = new IgnoreWalker();
        walker.Walk(Open(), _git.Path);
        var paths = walker.Rules.Keys.ToList();
        var output = _git.Run(
            Encoding.UTF8.GetBytes(string.Concat(paths.Select(path => path + "\0"))),
            "check-ignore", "-v", "-z", "--stdin", "--no-index", "--non-matching");
        var fields = Encoding.Latin1.GetString(output).Split('\0');
        Assert.Equal((paths.Count * 4) + 1, fields.Length);
        for (var i = 0; i < paths.Count; i++)
        {
            var source = Encoding.UTF8.GetString(Encoding.Latin1.GetBytes(fields[i * 4]));
            var expected = $"{source}|{fields[(i * 4) + 1]}|{fields[(i * 4) + 2]}|";
            var actual = walker.Rules[paths[i]].Replace(ExcludeFile, ".git/info/exclude", StringComparison.Ordinal);
            Assert.True(expected == actual, $"{context}, '{paths[i]}': Git says '{expected}' instead of '{actual}'.");
        }

        Assert.Equal(List("--ignored"), walker.IgnoredFiles);
        Assert.Equal(List("--directory", "--no-empty-directory"), walker.UntrackedEntries);

        // Git adds the directories that only contain ignored files, although no rule ignores them.
        var ignored = List("--ignored", "--directory");
        ignored.RemoveWhere(path => path.EndsWith('/') && !walker.IgnoredEntries.Contains(path));
        Assert.Equal(ignored, walker.IgnoredEntries);
        return walker.Rules;
    }

    private SortedSet<string> List(params string[] options) => new(
        _git.Git(["ls-files", "--others", "--exclude-standard", "-z", .. options]).Split('\0', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);
}
