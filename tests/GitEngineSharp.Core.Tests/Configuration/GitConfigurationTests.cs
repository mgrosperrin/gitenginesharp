using System.Globalization;
using System.Text;
using GitEngineSharp.Configuration;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.Configuration;

public sealed class GitConfigurationTests : IDisposable
{
    private readonly TestRepository _git = new();
    private readonly string _home;

    public GitConfigurationTests()
    {
        _home = Path.Join(_git.Root, "home");
        Directory.CreateDirectory(_home);
        _git.Environment["HOME"] = _home;
        _git.Environment["GIT_CONFIG_NOSYSTEM"] = "0";
        _git.Environment["GIT_CONFIG_SYSTEM"] = Path.Join(_git.Root, "system");
        _git.Environment["GIT_CONFIG_GLOBAL"] = Path.Join(_home, ".gitconfig");
    }

    private string LocalFile => Path.Join(_git.Path, ".git", "config");

    [Fact]
    public void Levels_and_includes_are_read_like_Git()
    {
        Write(
            "system",
            $"""
            [a]
                x = system
                y
            [include]
                path = {ToGitPath(Path.Join(_git.Root, "inc", "absolute"))}
                path = missing
            [includeIf "onbranch:mai?"]
                path = inc/branch
            [includeIf "onbranch:other"]
                path = inc/never
            [includeIf "unknown:x"]
                path = inc/never
            [includeIf "hasconfig:remote.*.url:https://example.com/**"]
                path = inc/url
            [includeIf "hasconfig:remote.*.url:https://example.org/**"]
                path = inc/never
            """);
        Write(
            "home/.gitconfig",
            $"""
            [user]
                name = Ada
            [include]
                path = ~/other
            [includeIf "gitdir:{ToGitPath(_git.Root)}/"]
                path = ../inc/directory
            [includeIf "gitdir:{ToGitPath(_git.Path)}"]
                path = ../inc/never
            [includeIf "gitdir:repo/"]
                path = ../inc/name
            [includeIf "gitdir:REPO/.git"]
                path = ../inc/never
            [includeIf "gitdir/i:REPO/.git"]
                path = ../inc/case
            [includeIf "gitdir:./**"]
                path = ../inc/never
            [includeIf "gitdir:~/"]
                path = ../inc/never
            """);
        Write("home/other", "[a]\n x = home\n");
        Write("inc/absolute", "[include]\n path = deeper/file\n[a]\n x = absolute\n");
        Write("inc/deeper/file", "[a \"Sub\"]\n x = deep\n");
        foreach (var name in new[] { "branch", "url", "directory", "name", "case", "never" })
        {
            Write($"inc/{name}", $"[a]\n x = {name}\n");
        }

        File.AppendAllText(LocalFile, "[include]\n path = ../../inc/relative\n[extensions]\n worktreeConfig = true\n[remote \"origin\"]\n url = https://example.com/a/b\n");
        Write("inc/relative", "[includeIf \"gitdir:./../repo/.git\"]\n path = never\n[a]\n x = relative\n");
        Write("repo/.git/config.worktree", "[a]\n x = worktree\n");
        _git.Environment["GIT_CONFIG_COUNT"] = "2";
        _git.Environment["GIT_CONFIG_KEY_0"] = "A.X";
        _git.Environment["GIT_CONFIG_VALUE_0"] = "environment";
        _git.Environment["GIT_CONFIG_KEY_1"] = "include.path";
        _git.Environment["GIT_CONFIG_VALUE_1"] = ToGitPath(Path.Join(_git.Root, "inc", "name"));

        var configuration = Load();

        var actual = configuration.Entries.Select(e => (GetScope(e.Level), e.Value is null ? e.Key : $"{e.Key}\n{e.Value}")).ToList();
        Assert.Equal(ReadWithGit(), actual);
        Assert.DoesNotContain(configuration.GetAll("a.x"), e => e.Value == "never");
        Assert.All(
            ["branch", "url", "directory", "name", "case", "deep", "home", "relative", "worktree"],
            name => Assert.Contains(configuration.Entries, e => e.Value == name));
        Assert.Equal("name", configuration.GetString("a.X"));
    }

    [Fact]
    public void Conditions_that_this_version_of_Git_may_not_know()
    {
        File.AppendAllText(
            LocalFile,
            $"""
            [includeIf "worktree:{ToGitPath(_git.Path)}"]
                path = ../../inc/worktree
            [includeIf "worktree/i:REPO"]
                path = ../../inc/case
            [includeIf "worktree:{ToGitPath(_git.Root)}/other/"]
                path = ../../inc/never
            [includeIf "hostname:buil*.example.com"]
                path = ../../inc/host
            [includeIf "hostname:build"]
                path = ../../inc/never
            """);
        foreach (var name in new[] { "worktree", "case", "host", "never" })
        {
            Write($"inc/{name}", $"[a]\n x = {name}\n");
        }

        var configuration = new GitConfiguration(GetSources() with { GetHostName = () => "build-1.example.com" });

        Assert.Equal(["worktree", "case", "host"], configuration.GetAll("a.x").Select(e => e.Value));
    }

    [Fact]
    public void Directory_reached_through_a_link_meets_both_conditions()
    {
        var link = Path.Join(_git.Root, "link");
        try
        {
            Directory.CreateSymbolicLink(link, _git.Path);
        }
        catch (IOException) when (OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows does not allow this user to create links.");
        }

        Write("home/.gitconfig", "[includeIf \"gitdir:link/\"]\n path = a\n[includeIf \"gitdir:repo/\"]\n path = b\n");
        Write("home/a", "[a]\n x = link\n");
        Write("home/b", "[a]\n x = real\n");

        var configuration = new GitConfiguration(GetSources() with { GitDirectory = Path.Join(link, ".git") });

        Assert.Equal(["link", "real"], configuration.GetAll("a.x").Select(e => e.Value));
    }

    [Theory]
    [InlineData("[include]\n path = .gitconfig\n")]
    [InlineData("[include]\n path = .gitconfig\n path = .gitconfig\n path = .gitconfig\n")]
    [InlineData("[include]\n path\n")]
    [InlineData("[include]\n path = ~nobody-has-this-name/x\n")]
    [InlineData("[includeIf \"hasconfig:remote.*.url:*\"]\n path = url\n")]
    [InlineData("[a\n")]
    public void Invalid_files_are_refused(string content)
    {
        Write("home/.gitconfig", content);
        Write("home/url", "[remote \"a\"]\n url = x\n");

        Assert.NotEqual(0, _git.TryRun("config", "--list").ExitCode);
        Assert.Throws<GitInvalidDataException>(Load);
    }

    [Fact]
    public void Files_that_include_each_other_many_times_are_refused_quickly()
    {
        // Ten levels of twenty files each: without a limit, there would be 20^10 files to read.
        for (var i = 0; i < 9; i++)
        {
            Write($"home/{i}", "[include]\n" + string.Concat(Enumerable.Repeat($" path = {i + 1}\n", 20)));
        }

        Write("home/9", "");
        Write("home/.gitconfig", "[include]\n path = 0\n");

        Assert.Throws<GitInvalidDataException>(Load);
    }

    [Fact]
    public void Error_does_not_show_the_content()
    {
        Write("home/.gitconfig", "[a]\n x = 1\n password = s3cr3t \\q\n");

        var error = Assert.Throws<GitInvalidDataException>(Load);

        Assert.DoesNotContain("s3cr3t", error.ToString(), StringComparison.Ordinal);
        Assert.Contains("line 3", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("s3cr3t", new GitConfigurationEntry("a.b", "s3cr3t", GitConfigurationLevel.Local, "f").ToString(), StringComparison.Ordinal);

        // A key can also contain a password.
        const string Key = "url.https://ada:s3cr3t@example.com/.insteadOf";
        Write("home/.gitconfig", "[url \"https://ada:s3cr3t@example.com/\"]\n insteadOf\n");
        var configuration = Load();
        Exception[] errors =
        [
            Assert.Throws<GitInvalidDataException>(() => configuration.GetString(Key)),
            Assert.Throws<GitInvalidDataException>(() => RemoteUrls.GetFetchUrls(configuration, "o")),
            Assert.Throws<ArgumentException>(() => configuration.GetString(Key + "_")),
        ];
        Assert.All(errors, e => Assert.DoesNotContain("s3cr3t", e.ToString(), StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("GIT_CONFIG_COUNT", "x")]
    [InlineData("GIT_CONFIG_COUNT", "-1")]
    [InlineData("GIT_CONFIG_COUNT", "1")]
    [InlineData("GIT_CONFIG_COUNT", "2000000000")]
    public void Inconsistent_variables_are_refused(string name, string value)
    {
        _git.Environment[name] = value;
        _git.Environment["GIT_CONFIG_KEY_0"] = "a.b";

        Assert.NotEqual(0, _git.TryRun("config", "--list").ExitCode);
        Assert.Throws<GitInvalidDataException>(Load);
    }

    [Fact]
    public void Values_are_converted_like_Git()
    {
        string[] values =
        [
            "", "true", "TRUE", "yes", "On", "false", "no", "off", "0", "1", "-1", "2", "maybe", "0x10", "0x", "010", "08", "1k", "1K", "2m", "3g", "1t",
            "1 k", " 5", "+5", "- 5", "1kk", "2147483647", "2147483648", "9223372036854775807", "9223372036854775808",
            "8388607g", "9000000000g", "-8g", "k",
        ];
        for (var i = 0; i < values.Length; i++)
        {
            File.AppendAllText(LocalFile, $"[v]\n k{i} = \"{values[i]}\"\n");
        }

        File.AppendAllText(LocalFile, "[v]\n none\n path = ~/x\n");
        var configuration = Load();

        foreach (var key in values.Select((_, i) => $"v.k{i}").Append("v.none"))
        {
            var boolean = _git.TryRun("config", "--type=bool", key);
            AssertSame(boolean.ExitCode, boolean.Output, () => configuration.GetBoolean(key)! == true ? "true" : "false");
            var integer = _git.TryRun("config", "--type=int", key);
            AssertSame(integer.ExitCode, integer.Output, () => $"{configuration.GetInteger(key)}");
        }

        Assert.Equal(_home + "/x", configuration.GetPath("v.path"));
        Assert.Throws<GitInvalidDataException>(() => configuration.GetString("v.none"));
        Assert.Throws<GitInvalidDataException>(() => configuration.GetPath("v.none"));
        Assert.Null(configuration.GetString("v.missing"));
        Assert.Null(configuration.GetBoolean("v.missing"));
        Assert.Null(configuration.GetInteger("v.missing"));
        Assert.Null(configuration.GetPath("v.missing"));

        static void AssertSame(int exitCode, string expected, Func<string> read)
        {
            if (exitCode == 0)
            {
                Assert.Equal(expected.TrimEnd('\n'), read());
            }
            else
            {
                Assert.Throws<GitInvalidDataException>(read);
            }
        }
    }

    [Fact]
    public void Random_rules_give_the_same_urls_as_Git()
    {
        string[] starts = ["https://", "https://a.com/", "https://a.com/x", "gh:", "git@a.com:", "https://a", "https://a.com/"];
        string[] targets = ["ssh://b.com/", "https://proxy/", "https://a.com/", "gh:"];
        string[] urls = ["https://a.com/x/y", "gh:x", "git@a.com:z", "https://c.com/", "/path"];
        var random = new Random(5);
        var original = File.ReadAllText(LocalFile);
        for (var i = 0; i < 80; i++)
        {
            var text = new StringBuilder(original).Append("[remote \"o\"]\n");
            for (var j = random.Next(1, 4); j > 0; j--)
            {
                text.Append(CultureInfo.InvariantCulture, $" url = {urls[random.Next(urls.Length)]}\n");
            }

            for (var j = random.Next(6) == 0 ? 2 : 0; j > 0; j--)
            {
                text.Append(CultureInfo.InvariantCulture, $" pushurl = {urls[random.Next(urls.Length)]}\n");
            }

            for (var j = random.Next(6); j > 0; j--)
            {
                var name = random.Next(3) == 0 ? "pushInsteadOf" : "insteadOf";
                text.Append(CultureInfo.InvariantCulture, $"[url \"{targets[random.Next(targets.Length)]}\"]\n {name} = {starts[random.Next(starts.Length)]}\n");
            }

            File.WriteAllText(LocalFile, text.ToString());
            var configuration = Load();

            Assert.Equal(_git.Git("remote", "get-url", "--all", "o"), string.Join('\n', RemoteUrls.GetFetchUrls(configuration, "o")));
            Assert.Equal(_git.Git("remote", "get-url", "--all", "--push", "o"), string.Join('\n', RemoteUrls.GetPushUrls(configuration, "o")));
        }
    }

    [Fact]
    public void Empty_url_removes_the_previous_ones()
    {
        File.AppendAllText(LocalFile, "[remote \"o\"]\n url = a\n url =\n url = b\n pushurl = c\n pushurl =\n");
        var configuration = Load();

        Assert.Equal(["b"], RemoteUrls.GetFetchUrls(configuration, "o"));
        Assert.Equal(["b"], RemoteUrls.GetPushUrls(configuration, "o"));
        Assert.Empty(RemoteUrls.GetFetchUrls(configuration, "unknown"));
    }

    [Fact]
    public void Each_level_is_changed_in_its_own_file()
    {
        var configuration = Load();
        configuration.Set("a.x", "system", GitConfigurationLevel.System);
        configuration.Set("a.x", "global", GitConfigurationLevel.Global);
        configuration.Set("a.x", "local");
        configuration.Set("a.y", "shared", GitConfigurationLevel.Worktree);
        configuration.Set("extensions.worktreeConfig", "true");
        configuration.Set("a.x", "worktree", GitConfigurationLevel.Worktree);
        configuration.Add("a.x", "worktree 2", GitConfigurationLevel.Worktree);

        Assert.Equal(ReadWithGit(), configuration.Entries.Select(e => (GetScope(e.Level), $"{e.Key}\n{e.Value}")));
        Assert.Equal(["system", "global", "local", "worktree", "worktree 2"], configuration.GetAll("a.x").Select(e => e.Value));
        Assert.Equal(GitConfigurationLevel.Local, configuration.GetAll("a.y").Single().Level);

        Assert.Throws<InvalidOperationException>(() => configuration.Set("a.x", "3", GitConfigurationLevel.Worktree));
        Assert.True(configuration.Remove("a.x", GitConfigurationLevel.Worktree));
        Assert.False(configuration.Remove("a.x", GitConfigurationLevel.Worktree));
        Assert.Equal("local", configuration.GetString("a.x"));
        Assert.Throws<ArgumentException>(() => configuration.Set("a.x", "v", GitConfigurationLevel.Environment));
        Assert.Throws<ArgumentException>(() => configuration.Set("a.x", "a\0b"));
        Assert.Throws<ArgumentException>(() => new GitConfiguration(new ConfigurationSources()).Set("a.x", "v"));
        Assert.Empty(Directory.GetFiles(_git.Root, "*.lock", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("")]
    [InlineData("a")]
    [InlineData(".a")]
    [InlineData("a.")]
    [InlineData("a.1b")]
    [InlineData("a.b_c")]
    [InlineData("a_b.c")]
    [InlineData("a.b\nc.d")]
    public void Invalid_keys_are_refused(string key)
    {
        var configuration = Load();
        Assert.NotEqual(0, _git.TryRun("config", key, "v").ExitCode);
        Assert.Throws<ArgumentException>(() => configuration.GetString(key));
        Assert.Throws<ArgumentException>(() => configuration.Set(key, "v"));
    }

    [Fact]
    public void Locked_or_invalid_file_is_left_as_it_is()
    {
        var configuration = Load();
        var before = File.ReadAllText(LocalFile);
        File.WriteAllText(LocalFile + ".lock", "");

        Assert.Throws<GitLockedException>(() => configuration.Set("a.b", "c"));

        Assert.True(File.Exists(LocalFile + ".lock"));
        Assert.Equal(before, File.ReadAllText(LocalFile));
        File.Delete(LocalFile + ".lock");
        File.WriteAllText(LocalFile, "[a");
        Assert.Throws<GitInvalidDataException>(() => configuration.Set("a.b", "c"));
        Assert.Equal("[a", File.ReadAllText(LocalFile));
        Assert.False(File.Exists(LocalFile + ".lock"));
    }

    [Fact]
    public void Links_and_permissions_are_kept()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var target = Path.Join(_git.Root, "target");
        File.WriteAllText(target, "[a]\n");
        File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.CreateSymbolicLink(Path.Join(_home, ".gitconfig"), target);

        Load().Set("a.b", "c", GitConfigurationLevel.Global);

        Assert.NotNull(new FileInfo(Path.Join(_home, ".gitconfig")).LinkTarget);
        Assert.Equal("[a]\n\tb = c\n", File.ReadAllText(target));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(target));
    }

    [Fact]
    public async Task Concurrent_changes_are_not_lost()
    {
        var count = 0;
        await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(
            () =>
            {
                var configuration = Load();
                for (var j = 0; j < 10; j++)
                {
                    try
                    {
                        configuration.Add($"a{i}.b", $"{j}");
                        Interlocked.Increment(ref count);
                    }
                    catch (GitLockedException)
                    {
                        // Reported, so not lost.
                    }
                }
            },
            TestContext.Current.CancellationToken)));

        Assert.InRange(count, 1, 80);
        Assert.Equal(count, Load().Entries.Count(e => e.Key.EndsWith(".b", StringComparison.Ordinal)));
    }

    [Fact]
    public void Files_of_the_user_are_found_like_Git()
    {
        var variables = new Dictionary<string, string> { ["HOME"] = "/h", ["XDG_CONFIG_HOME"] = "" };
        Assert.Equal([Path.Join("/h", ".config", "git", "config"), Path.Join("/h", ".gitconfig")], GetFiles());
        variables["XDG_CONFIG_HOME"] = "/x";
        Assert.Equal([Path.Join("/x", "git", "config"), Path.Join("/h", ".gitconfig")], GetFiles());
        variables["GIT_CONFIG_GLOBAL"] = "/g";
        Assert.Equal(["/g"], GetFiles());
        variables["GIT_CONFIG_NOSYSTEM"] = "yes";
        Assert.Null(ConfigurationSources.FromEnvironment(variables.GetValueOrDefault).SystemFile);

        IReadOnlyList<string> GetFiles() => ConfigurationSources.FromEnvironment(variables.GetValueOrDefault).GlobalFiles;
    }

    [Fact]
    public void File_of_the_computer_is_found_from_the_program()
    {
        var program = OperatingSystem.IsWindows() ? "git.exe" : "git";
        Write("install/bin/" + program, "");
        Write("install/etc/gitconfig", "");
        var path = string.Join(Path.PathSeparator, "relative", Path.Join(_git.Root, "missing"), Path.Join(_git.Root, "install", "bin"));

        Assert.Equal(
            Path.Join(_git.Root, "install", "etc", "gitconfig"),
            ConfigurationSources.FromEnvironment(name => name == "PATH" ? path : null).SystemFile);
    }

    public void Dispose() => _git.Dispose();

    private static string GetScope(GitConfigurationLevel level) => level switch
    {
        GitConfigurationLevel.Environment => "command",
        _ => level.ToString().ToLowerInvariant(),
    };

    private static string ToGitPath(string path) => path.Replace('\\', '/');

    private List<(string Scope, string Value)> ReadWithGit() =>
        [.. _git.Git("config", "--list", "--show-scope", "-z").TrimEnd('\0').Split('\0').Chunk(2).Select(pair => (pair[0], pair[1]))];

    private ConfigurationSources GetSources() => ConfigurationSources.FromEnvironment(_git.Environment.GetValueOrDefault) with
    {
        GitDirectory = Path.Join(_git.Path, ".git"),
        CommonDirectory = Path.Join(_git.Path, ".git"),
        WorkTree = _git.Path,
        GetBranch = () => "main",
    };

    private GitConfiguration Load() => new(GetSources());

    private void Write(string path, string content)
    {
        var file = Path.Join(_git.Root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
    }
}
