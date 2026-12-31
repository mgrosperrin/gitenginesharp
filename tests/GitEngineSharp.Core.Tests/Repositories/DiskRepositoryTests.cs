using System.Diagnostics;
using GitEngineSharp.Files;
using GitEngineSharp.Repositories;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.Repositories;

public sealed class DiskRepositoryTests : IDisposable
{
    private static readonly string[] FilesToCompare =
        ["", "HEAD", "config", "objects", "objects/pack", "refs", "refs/heads", "info", "info/exclude", "description"];

    private readonly TestRepository _git = new();
    private bool _isOwned = true;

    private string GitDirectory => Path.Join(_git.Path, ".git");

    [Fact]
    public void Working_tree_and_its_directory_are_opened()
    {
        foreach (var path in new[] { _git.Path, _git.Path + "/", GitDirectory })
        {
            var repository = Open(path);
            Assert.Equal(_git.Path, repository.WorkTree);
            Assert.Equal(GitDirectory, repository.Location.GitDirectory);
            Assert.Equal(GitDirectory, repository.Location.CommonDirectory);
            Assert.Equal(GitHashAlgorithm.Sha1, repository.Format.HashAlgorithm);
            Assert.Equal("0", repository.Configuration.GetString("core.repositoryFormatVersion"));
            Assert.Null(repository.SharedPermissions);
        }
    }

    [Fact]
    public void Bare_repository_is_opened()
    {
        _git.Git("init", "-q", "--bare", "--object-format=sha256", "../bare.git");
        var repository = Open(Path.Join(_git.Root, "bare.git"));
        Assert.Null(repository.WorkTree);
        Assert.Equal(GitHashAlgorithm.Sha256, repository.Format.HashAlgorithm);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Additional_worktree_is_opened(bool hasWorktreeConfiguration)
    {
        _git.Git("commit", "-q", "--allow-empty", "-m", "m");
        if (hasWorktreeConfiguration)
        {
            _git.Git("config", "extensions.worktreeConfig", "true");
            _git.Git("config", "--worktree", "a.b", "main");
        }

        _git.Git("worktree", "add", "-q", "../other");
        var path = Path.Join(_git.Root, "other");
        var directory = Path.Join(GitDirectory, "worktrees", "other");
        if (hasWorktreeConfiguration)
        {
            File.WriteAllText(Path.Join(directory, "config.worktree"), "[a]\n b = other\n");
        }

        foreach (var repository in new[] { Open(path), Open(directory) })
        {
            Assert.Equal(path, repository.WorkTree);
            Assert.Equal(directory, repository.Location.GitDirectory);
            Assert.Equal(GitDirectory, repository.Location.CommonDirectory);
            Assert.True(repository.Location.IsLinkedWorktree);
            Assert.Equal(hasWorktreeConfiguration ? "other" : null, repository.Configuration.GetString("a.b"));
        }

        Assert.Equal(hasWorktreeConfiguration ? "main" : null, Open(_git.Path).Configuration.GetString("a.b"));
    }

    [Fact]
    public void Submodule_is_opened()
    {
        _git.Git("commit", "-q", "--allow-empty", "-m", "m");
        _git.Git("-c", "protocol.file.allow=always", "submodule", "--quiet", "add", GitDirectory.Replace('\\', '/'), "sub/module");
        var path = Path.Join(_git.Path, "sub", "module");
        foreach (var repository in new[] { Open(path), Open(Path.Join(GitDirectory, "modules", "sub", "module")) })
        {
            Assert.Equal(path, repository.WorkTree);
            Assert.False(repository.Location.IsLinkedWorktree);
        }
    }

    [Theory]
    [InlineData("core.repositoryFormatVersion", "2")]
    [InlineData("extensions.unknown", "x")]
    [InlineData("extensions.objectStorage", "other")]
    [InlineData("extensions.refStorage", "other")]
    [InlineData("extensions.objectFormat", "md5")]
    public void Unknown_format_is_refused(string key, string value)
    {
        _git.Git("config", "core.repositoryFormatVersion", "1");
        _git.Git("config", key, value);

        Assert.NotEqual(0, _git.TryRun("rev-parse", "HEAD").ExitCode);
        var error = Assert.Throws<GitFeatureNotSupportedException>(() => Open(_git.Path));
        Assert.Equal(GitFeature.RepositoryFormat, error.Feature);
    }

    [Theory]
    [InlineData("0", "extensions.unknown", "x", true)]
    [InlineData("0", "extensions.preciousObjects", "true", true)]
    [InlineData("0", "extensions.objectFormat", "sha1", false)]
    [InlineData("0", "extensions.noop-v1", "x", false)]
    [InlineData("1", "extensions.noop-v1", "x", true)]
    [InlineData("1", "extensions.noop", "x", true)]
    [InlineData("x", "a.b", "x", false)]
    [InlineData("0", "core.bare", "maybe", false)]
    [InlineData("0", "extensions.worktreeConfig", "maybe", false)]
    public void Extensions_are_accepted_like_Git(string version, string key, string value, bool isAccepted)
    {
        var name = key.Split('.');
        File.AppendAllText(Path.Join(GitDirectory, "config"), $"[core]\n repositoryFormatVersion = {version}\n[{name[0]}]\n {name[1]} = {value}\n");

        Assert.Equal(isAccepted, _git.TryRun("rev-parse", "--git-dir").ExitCode == 0);
        if (isAccepted)
        {
            Open(_git.Path);
        }
        else
        {
            Assert.Throws<GitInvalidDataException>(() => Open(_git.Path));
        }
    }

    [Fact]
    public void Extensions_are_ignored_without_a_version()
    {
        _git.Git("config", "--unset", "core.repositoryFormatVersion");
        _git.Git("config", "extensions.objectFormat", "sha256");
        Assert.Equal("sha1", _git.Git("rev-parse", "--show-object-format"));
        Assert.Equal(GitHashAlgorithm.Sha1, Open(_git.Path).Format.HashAlgorithm);
    }

    [Fact]
    public void Partial_clone_is_recognized()
    {
        _git.Git("config", "extensions.partialClone", "origin");
        Assert.Equal("origin", Open(_git.Path).Format.PartialCloneRemote);
    }

    [Fact]
    public void Working_tree_can_be_elsewhere()
    {
        _git.Git("config", "core.worktree", "../../elsewhere");
        Directory.CreateDirectory(Path.Join(_git.Root, "elsewhere"));
        Assert.Equal(Path.Join(_git.Root, "elsewhere"), Open(_git.Path).WorkTree);

        _git.Git("config", "core.bare", "true");
        Assert.Throws<GitInvalidDataException>(() => Open(_git.Path));
    }

    [Theory]
    [InlineData("ref: refs/heads/x", true)]
    [InlineData("ref:refs/heads/x\n", true)]
    [InlineData("ref: heads/x\n", false)]
    [InlineData("0123456789012345678901234567890123456789\n", true)]
    [InlineData("01234\n", false)]
    [InlineData("", false)]
    public void Directory_without_a_valid_head_is_not_a_repository(string head, bool isValid)
    {
        File.WriteAllText(Path.Join(GitDirectory, "HEAD"), head);
        Assert.Equal(isValid, _git.TryRun("rev-parse", "--git-dir").ExitCode == 0);
        if (isValid)
        {
            Open(_git.Path);
        }
        else
        {
            Assert.Throws<GitException>(() => Open(_git.Path));
        }
    }

    [Theory]
    [InlineData("gitdir: ../repo/.git", true)]
    [InlineData("gitdir: ../repo/.git\r\n\n", true)]
    [InlineData("gitdir: ../missing\n", false)]
    [InlineData("gitdir:../repo/.git\n", false)]
    [InlineData("gitdir: \n", false)]
    [InlineData("", false)]
    public void Git_files_are_read_like_Git(string content, bool isValid)
    {
        var path = Path.Join(_git.Root, "linked");
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Join(path, ".git"), content);

        Assert.Equal(isValid, _git.TryRun("-C", path, "rev-parse", "--git-dir").ExitCode == 0);
        if (isValid)
        {
            Assert.Equal(GitDirectory, Open(path).Location.GitDirectory);
        }
        else
        {
            Assert.Throws<GitInvalidDataException>(() => Open(path));
        }
    }

    [Fact]
    public void Parents_are_searched_only_on_request()
    {
        var path = Path.Join(_git.Path, "a", "b");
        Directory.CreateDirectory(path);
        Assert.Throws<GitException>(() => Open(path));
        Assert.Throws<GitException>(() => Open(Path.Join(_git.Root, "missing")));
        Assert.Equal(_git.Path, DiskRepository.Find(path, GetEnvironment()));
        Assert.Null(DiskRepository.Find(path, GetEnvironment() with { CeilingDirectories = new HashSet<string> { Path.Join(_git.Path, "a") } }));

        Assert.Null(DiskRepository.Find(path, GetEnvironment() with { CeilingDirectories = new HashSet<string> { _git.Path } }));
        Assert.Equal(_git.Path, DiskRepository.Find(_git.Path, GetEnvironment() with { CeilingDirectories = new HashSet<string> { _git.Path } }));

        _git.Git("init", "-q", "--bare", "a/bare");
        var bare = Path.Join(_git.Path, "a", "bare");
        Assert.Equal(bare, DiskRepository.Find(Path.Join(bare, "objects"), GetEnvironment()));
        SetGlobal("[safe]\n bareRepository = explicit\n");
        Assert.Throws<GitException>(() => DiskRepository.Find(Path.Join(bare, "objects"), GetEnvironment()));
        Assert.Equal(_git.Path, DiskRepository.Find(path, GetEnvironment()));
        Open(bare);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData(" directory = *\n", true)]
    [InlineData(" directory = *\n directory =\n", false)]
    [InlineData(" directory = {0}\n", true)]
    [InlineData(" directory = {0}/\n", true)]
    [InlineData(" directory = {0}/.git\n", false)]
    [InlineData(" directory = {0}x\n", false)]
    [InlineData(" directory = {1}/*\n", true)]
    [InlineData(" directory = {1}\n", false)]
    [InlineData(" directory = repo\n", false)]
    public void Repository_of_another_user_is_refused_unless_it_is_declared_safe(string setting, bool isAllowed)
    {
        _isOwned = false;

        // An invalid configuration shows that it is not even read if the repository is refused.
        File.WriteAllText(Path.Join(GitDirectory, "config"), "[invalid");
        SetGlobal("[safe]\n" + setting
            .Replace("{0}", _git.Path.Replace('\\', '/'), StringComparison.Ordinal)
            .Replace("{1}", _git.Root.Replace('\\', '/'), StringComparison.Ordinal));

        var error = Assert.ThrowsAny<GitException>(() => Open(_git.Path));

        Assert.Equal(isAllowed, error is GitInvalidDataException);
        Assert.Equal(!isAllowed, error.Message.Contains("safe.directory", StringComparison.Ordinal));
    }

    [Fact]
    public void Links_to_the_repository_of_another_user_are_followed_before_the_check()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        // The user owns the links, but not the repository.
        Directory.CreateSymbolicLink(Path.Join(_git.Root, "link"), GitDirectory);
        var tree = Path.Join(_git.Root, "tree");
        Directory.CreateDirectory(tree);
        File.WriteAllText(Path.Join(tree, ".git"), "gitdir: ../link\n");
        var linkedTree = Path.Join(_git.Root, "linked-tree");
        Directory.CreateDirectory(linkedTree);
        Directory.CreateSymbolicLink(Path.Join(linkedTree, ".git"), GitDirectory);
        var environment = GetEnvironment() with { IsOwned = path => !path.StartsWith(_git.Path, StringComparison.Ordinal) };

        foreach (var path in new[] { Path.Join(_git.Root, "link"), tree, linkedTree })
        {
            Assert.Equal(GitDirectory, Open(path).Location.GitDirectory);
            var error = Assert.Throws<GitException>(() => DiskRepository.Open(path, new GitRepositoryOptions(), environment));
            Assert.Contains("safe.directory", error.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Link_of_another_user_is_refused()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var tree = Path.Join(_git.Root, "tree");
        Directory.CreateDirectory(tree);
        var link = Path.Join(tree, ".git");
        var store = Path.Join(_git.Root, "store");
        _git.Git("init", "-q", "--bare", store);
        _git.Git("config", "--file", Path.Join(store, "config"), "core.bare", "false");
        Directory.CreateSymbolicLink(link, store);
        var environment = GetEnvironment() with { IsOwned = path => path != link };

        foreach (var path in new[] { tree, link, link + "/" })
        {
            Assert.Equal(tree, Open(path).WorkTree);
            Assert.Throws<GitException>(() => DiskRepository.Open(path, new GitRepositoryOptions(), environment));
        }
    }

    [Fact]
    public void Very_long_path_is_refused_quickly()
    {
        var tree = Path.Join(_git.Root, "tree");
        Directory.CreateDirectory(tree);
        File.WriteAllText(Path.Join(tree, ".git"), "gitdir: " + string.Concat(Enumerable.Repeat("a/", 100_000)));
        var watch = Stopwatch.StartNew();
        Assert.Throws<GitInvalidDataException>(() => Open(tree));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void Parent_directory_applies_after_links_like_Git()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        _git.Git("init", "-q", "--bare", "../deep/target.git");
        _git.Git("init", "-q", "--bare", "../tree/target.git");
        Directory.CreateDirectory(Path.Join(_git.Root, "deep", "sub"));
        var tree = Path.Join(_git.Root, "tree");
        Directory.CreateSymbolicLink(Path.Join(tree, "s"), Path.Join(_git.Root, "deep", "sub"));
        File.WriteAllText(Path.Join(tree, ".git"), "gitdir: s/../target.git\n");

        var expected = Path.Join(_git.Root, "deep", "target.git");
        Assert.Equal(expected, _git.Git("-C", tree, "rev-parse", "--absolute-git-dir"));
        Assert.Equal(expected, Open(tree).Location.GitDirectory);

        // The path in a file is relative to where the link to this file is.
        var linkedTree = Path.Join(_git.Root, "linked", "tree");
        Directory.CreateDirectory(linkedTree);
        File.WriteAllText(Path.Join(_git.Root, "file"), "gitdir: ../../deep/target.git\n");
        Directory.CreateSymbolicLink(Path.Join(linkedTree, ".git"), Path.Join(_git.Root, "file"));
        Assert.Equal(expected, _git.Git("-C", linkedTree, "rev-parse", "--absolute-git-dir"));
        Assert.Equal(expected, Open(linkedTree).Location.GitDirectory);
    }

    [Fact]
    public async Task Pipe_does_not_block()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var tree = Path.Join(_git.Root, "tree");
        Directory.CreateDirectory(tree);
        using (var process = Process.Start("mkfifo", Path.Join(tree, ".git")))
        {
            await process.WaitForExitAsync(TestContext.Current.CancellationToken);
            Assert.Equal(0, process.ExitCode);
        }

        await Task.Run(() => Assert.Throws<GitException>(() => Open(tree)), TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    [Fact]
    public void Repository_cannot_declare_itself_safe()
    {
        _isOwned = false;
        _git.Git("config", "safe.directory", "*");
        Assert.Throws<GitException>(() => Open(_git.Path));
    }

    [Fact]
    public void Owner_of_a_file_is_known()
    {
        var file = Path.Join(_git.Root, "file");
        File.WriteAllText(file, "x");
        Assert.True(FileOwner.IsCurrentUser(file, null));
        Assert.True(FileOwner.IsCurrentUser(_git.Path, null));
        if (OperatingSystem.IsLinux() && !Environment.IsPrivilegedProcess)
        {
            Assert.False(FileOwner.IsCurrentUser("/etc", null));
            Assert.False(FileOwner.IsCurrentUser("/etc/passwd", "0"));
        }
        else if (OperatingSystem.IsWindows())
        {
            Assert.False(FileOwner.IsCurrentUser(Environment.SystemDirectory, null));
        }
    }

    [Theory]
    [InlineData(false, GitHashAlgorithm.Sha1)]
    [InlineData(true, GitHashAlgorithm.Sha1)]
    [InlineData(false, GitHashAlgorithm.Sha256)]
    public void Created_repository_is_the_same_as_with_Git(bool isBare, GitHashAlgorithm algorithm)
    {
        var path = Path.Join(_git.Root, "new", "mine");
        RepositoryCreator.Create(path, isBare, "topic/x", algorithm, GetEnvironment());

        var name = algorithm == GitHashAlgorithm.Sha1 ? "sha1" : "sha256";
        string[] options = isBare ? ["--bare"] : [];
        _git.Git(["init", "-q", CreateTemplateOption(), "-b", "topic/x", $"--object-format={name}", .. options, "../theirs"]);
        var mine = isBare ? path : Path.Join(path, ".git");
        var theirs = isBare ? Path.Join(_git.Root, "theirs") : Path.Join(_git.Root, "theirs", ".git");
        Assert.Equal(List(theirs), List(mine));
        Assert.Equal(File.ReadAllText(Path.Join(theirs, "HEAD")), File.ReadAllText(Path.Join(mine, "HEAD")));
        Assert.Equal(
            _git.Git("config", "--file", Path.Join(theirs, "config"), "--list").Split('\n').Order(),
            _git.Git("config", "--file", Path.Join(mine, "config"), "--list").Split('\n').Order());
        Assert.Equal(GetModes(theirs), GetModes(mine));

        // Git can use it.
        if (!isBare)
        {
            File.WriteAllText(Path.Join(path, "file"), "x");
            _git.Git("-C", path, "add", "file");
            _git.Git("-C", path, "commit", "-q", "-m", "m");
            _git.Git("-C", path, "fsck", "--strict");
        }

        Assert.Equal(isBare ? null : path, Open(path).WorkTree);
        Assert.Equal(algorithm, Open(path).Format.HashAlgorithm);
        Assert.Throws<GitException>(() => RepositoryCreator.Create(path, isBare, null, null, GetEnvironment()));

        static IEnumerable<string> List(string directory) => Directory.EnumerateFileSystemEntries(directory, "*", SearchOption.AllDirectories)
            .Where(f => !f.EndsWith(".sample", StringComparison.Ordinal) && Path.GetFileName(f) != "branches")
            .Select(f => Path.GetRelativePath(directory, f)).Order(StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("group")]
    [InlineData("true")]
    [InlineData("1")]
    [InlineData("all")]
    [InlineData("0640")]
    [InlineData("0777")]
    [InlineData("02770")]
    [InlineData("0x1")]
    [InlineData("umask")]
    [InlineData("false")]
    public void Shared_repository_has_the_permissions_of_Git(string value)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        SetGlobal($"[core]\n sharedRepository = {value}\n[init]\n defaultBranch = trunk\n");
        _git.Environment["GIT_CONFIG_GLOBAL"] = Path.Join(_git.Root, "global");
        _git.Git("init", "-q", CreateTemplateOption(), "../theirs");
        RepositoryCreator.Create(Path.Join(_git.Root, "mine"), isBare: false, null, null, GetEnvironment());

        Assert.Equal(GetModes(Path.Join(_git.Root, "theirs", ".git")), GetModes(Path.Join(_git.Root, "mine", ".git")));
        Assert.Equal(
            _git.Git("config", "--file", "../theirs/.git/config", "--list").Split('\n').Order(),
            _git.Git("config", "--file", "../mine/.git/config", "--list").Split('\n').Order());
        Assert.Equal("ref: refs/heads/trunk\n", File.ReadAllText(Path.Join(_git.Root, "mine", ".git", "HEAD")));
    }

    [Theory]
    [InlineData("0400")]
    [InlineData("other")]
    [InlineData("99999999999")]
    public void Invalid_sharing_is_refused(string value)
    {
        SetGlobal($"[core]\n sharedRepository = {value}\n");
        Assert.ThrowsAny<GitException>(() => RepositoryCreator.Create(Path.Join(_git.Root, "mine"), isBare: false, null, null, GetEnvironment()));
        Assert.False(Directory.Exists(Path.Join(_git.Root, "mine")));
    }

    [Fact]
    public void Template_is_copied()
    {
        var template = Path.Join(_git.Root, "template");
        Directory.CreateDirectory(Path.Join(template, "hooks"));
        File.WriteAllText(Path.Join(template, "hooks", "pre-commit"), "exit 1");
        File.WriteAllText(Path.Join(template, "config"), "# mine\n[a]\n b = c\n[core]\n bare = true\n");
        File.WriteAllText(Path.Join(template, ".hidden"), "");
        SetGlobal($"[init]\n templateDir = {template.Replace('\\', '/')}\n");

        var path = Path.Join(_git.Root, "mine");
        RepositoryCreator.Create(path, isBare: false, null, null, GetEnvironment());

        Assert.True(File.Exists(Path.Join(path, ".git", "hooks", "pre-commit")));
        Assert.False(File.Exists(Path.Join(path, ".git", ".hidden")));
        Assert.StartsWith("# mine\n", File.ReadAllText(Path.Join(path, ".git", "config")), StringComparison.Ordinal);
        Assert.Equal("c", Open(path).Configuration.GetString("a.b"));
        Assert.Equal(path, Open(path).WorkTree);
    }

    [Fact]
    public void Nothing_is_created_if_something_is_not_supported()
    {
        var path = Path.Join(_git.Root, "mine");
        Assert.Throws<GitFeatureNotSupportedException>(
            () => RepositoryCreator.Create(path, false, null, null, GetEnvironment() with { DefaultReferenceFormat = "reftable" }));
        Assert.Throws<GitInvalidDataException>(() => RepositoryCreator.Create(path, false, null, null, GetEnvironment() with { DefaultHash = "md5" }));
        Assert.Throws<GitException>(() => RepositoryCreator.Create(path, false, null, null, GetEnvironment() with { TemplateDirectory = path }));
        Assert.Throws<ArgumentException>(() => RepositoryCreator.Create(path, false, "a..b", null, GetEnvironment()));
        Assert.False(Directory.Exists(path));

        Directory.CreateDirectory(Path.Join(path, ".git"));
        File.WriteAllText(Path.Join(path, ".git", "precious"), "x");
        Assert.Throws<GitException>(() => RepositoryCreator.Create(path, false, null, null, GetEnvironment()));
        Assert.Single(Directory.GetFileSystemEntries(Path.Join(path, ".git")));
    }

    public void Dispose() => _git.Dispose();

    private static List<string> GetModes(string directory) => OperatingSystem.IsWindows()
        ? []
        : [
            .. FilesToCompare.Select(name => $"{name} {(OperatingSystem.IsWindows() ? default : File.GetUnixFileMode(Path.Join(directory, name)))}"),
        ];

    /// <summary>Replaces the template of Git, since each machine can give other permissions to its files.</summary>
    private string CreateTemplateOption()
    {
        var path = Path.Join(_git.Root, "template");
        Directory.CreateDirectory(Path.Join(path, "info"));
        Directory.CreateDirectory(Path.Join(path, "hooks"));
        File.WriteAllText(Path.Join(path, "description"), "description");
        File.WriteAllText(Path.Join(path, "info", "exclude"), "");
        return $"--template={path}";
    }

    private void SetGlobal(string content) => File.WriteAllText(Path.Join(_git.Root, "global"), content);

    private RepositoryEnvironment GetEnvironment()
    {
        var variables = new Dictionary<string, string>
        {
            ["GIT_CONFIG_NOSYSTEM"] = "1",
            ["GIT_CONFIG_GLOBAL"] = Path.Join(_git.Root, "global"),
        };
        return RepositoryEnvironment.Read(variables.GetValueOrDefault) with { IsOwned = _ => _isOwned };
    }

    private DiskRepository Open(string path) => DiskRepository.Open(path, new GitRepositoryOptions(), GetEnvironment());
}
