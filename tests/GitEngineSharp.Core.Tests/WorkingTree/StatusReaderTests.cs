using System.Text;
using GitEngineSharp.Core.Tests.Staging;
using GitEngineSharp.Tests;
using GitEngineSharp.WorkingTree;

namespace GitEngineSharp.Core.Tests.WorkingTree;

public sealed class StatusReaderTests : IDisposable
{
    private static readonly GitStatusOptions Updating = new();
    private static readonly DateTime Old = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly TestRepository _git = StatusSample.Create();

    public void Dispose() => _git.Dispose();

    [Fact]
    public void Empty_repository_is_clean()
    {
        var status = _git.CheckStatus();
        Assert.True(status.IsClean);
        Assert.Null(status.HeadId);
        Assert.Null(status.Upstream);
        Assert.Equal("refs/heads/main", status.Branch);
        Assert.Equal(GitOperations.None, status.Operations);

        _git.WriteFile("file", "1");
        Assert.False(_git.CheckStatus().IsClean);
        _git.Git("add", ".");
        Assert.Equal(GitFileStatus.Added, Assert.Single(_git.CheckStatus().Entries).IndexStatus);
    }

    [Fact]
    public void Empty_tree_can_be_missing()
    {
        var tree = _git.GitWithInput([], "hash-object", "-t", "tree", "--stdin");
        var commit = _git.GitWithInput(
            Encoding.ASCII.GetBytes($"tree {tree}\nauthor a <a@b> 1 +0000\ncommitter a <a@b> 1 +0000\n\n1\n"), "hash-object", "-t", "commit", "-w", "--stdin");
        _git.Git("update-ref", "HEAD", commit);
        Assert.False(File.Exists(Path.Join(_git.Path, ".git", "objects", tree[..2], tree[2..])));
        Assert.True(_git.CheckStatus().IsClean);
    }

    [Fact]
    public void Removed_file_that_still_exists_gives_two_entries()
    {
        Commit("file", "1");
        _git.Git("rm", "-q", "--cached", "file");
        var entries = _git.CheckStatus().Entries;
        Assert.Equal([GitFileStatus.Deleted, GitFileStatus.Unchanged], entries.Select(e => e.IndexStatus));
        Assert.Equal([GitFileStatus.Unchanged, GitFileStatus.Untracked], entries.Select(e => e.WorkingTreeStatus));
        Assert.Equal("Deleted, Unchanged: file", entries[0].ToString());
    }

    [Fact]
    public void Detached_head_has_no_branch()
    {
        Commit("file", "1");
        _git.Git("checkout", "-q", "--detach");
        var status = _git.CheckStatus();
        Assert.Null(status.Branch);
        Assert.Equal(_git.Git("rev-parse", "HEAD"), status.HeadId.ToString());
        Assert.True(status.IsClean);
    }

    [Fact]
    public void Default_mode_comes_from_the_configuration()
    {
        _git.WriteFile("dir/file", "");
        Check(["dir/"]);
        foreach (var (value, expected) in new[] { ("no", ""), ("normal", "dir/"), ("all", "dir/file") })
        {
            _git.Git("config", "status.showUntrackedFiles", value);
            Check(expected.Length == 0 ? [] : [expected]);
            _git.CheckStatus();
        }

        // Only recent versions of Git accept these.
        _git.Git("config", "status.showUntrackedFiles", "false");
        Check([]);
        Assert.Throws<ArgumentException>(() => _git.GetStatus(new GitStatusOptions { IgnoredFiles = GitIgnoredFilesMode.Matching }));
        _git.Git("config", "status.showUntrackedFiles", "true");
        Check(["dir/"]);
        _git.Git("config", "status.showUntrackedFiles", "other");
        Assert.Throws<GitInvalidDataException>(() => _git.GetStatus());

        void Check(string[] paths) => Assert.Equal(paths, _git.GetStatus().Entries.Select(e => e.Path.ToString()));
    }

    [Fact]
    public void Repository_without_working_tree_is_refused()
    {
        _git.Git("config", "core.bare", "true");
        Assert.Contains("working tree", Assert.Throws<GitException>(() => _git.GetStatus()).Message, StringComparison.Ordinal);
        _git.Git("config", "core.bare", "false");
        _git.Git("config", "core.worktree", Path.Join(_git.Root, "missing").Replace('\\', '/'));
        Assert.Throws<DirectoryNotFoundException>(() => _git.GetStatus());
    }

    [Fact]
    public void Operations_in_progress_are_found()
    {
        Commit("file", "1\n");
        _git.Git("checkout", "-q", "-b", "other");
        Commit("file", "2\n");
        _git.Git("checkout", "-q", "main");
        Commit("file", "3\n");
        Check(GitOperations.Merge, ["merge", "other"], ["merge", "--abort"]);
        Check(GitOperations.CherryPick, ["cherry-pick", "other"], ["cherry-pick", "--abort"]);
        Check(GitOperations.Rebase, ["rebase", "other"], ["rebase", "--abort"]);
        Check(GitOperations.Rebase, ["rebase", "--apply", "other"], ["rebase", "--abort"]);
        Check(GitOperations.Revert, ["revert", "--no-edit", "HEAD~1"], ["revert", "--abort"]);
        Check(GitOperations.Bisect, ["bisect", "start"], ["bisect", "reset"]);

        File.WriteAllText(Path.Join(_git.Root, "patch"), _git.Git("format-patch", "-1", "--stdout", "other") + "\n");
        Check(GitOperations.ApplyMailbox, ["am", "../patch"], ["am", "--abort"]);

        // The first commit of the series is skipped by a commit: only the list of the others remains.
        _git.Git("branch", "series", "other");
        _git.Git("checkout", "-q", "series");
        Commit("second", "1\n");
        Commit("file", "4\n");
        _git.Git("checkout", "-q", "main");
        _git.TryRun("cherry-pick", "main..series");
        _git.Git("checkout", "-q", "-f", "HEAD", "--", ".");
        _git.Git("commit", "-q", "--allow-empty", "-m", "resolved");
        Assert.Equal(GitOperations.CherryPick, _git.CheckStatus().Operations);

        void Check(GitOperations expected, string[] start, string[] stop)
        {
            _git.TryRun(start);
            Assert.Equal(expected, _git.CheckStatus().Operations);
            _git.Git(stop);
            Assert.Equal(GitOperations.None, _git.CheckStatus().Operations);
        }
    }

    [Fact]
    public void Real_conflicts_have_the_right_kind()
    {
        foreach (var file in new[] { "both", "ours", "theirs", "renamed" })
        {
            _git.WriteFile(file, $"{file} 1\n{file} 2\n{file} 3\n");
        }

        Commit("base", "");
        _git.Git("checkout", "-q", "-b", "other");
        _git.Git("mv", "renamed", "renamed-theirs");
        _git.Git("rm", "-q", "theirs");
        _git.WriteFile("ours", "changed\n");
        _git.WriteFile("both", "theirs\n");
        Commit("new", "theirs\n");
        _git.Git("checkout", "-q", "main");
        _git.Git("mv", "renamed", "renamed-ours");
        _git.Git("rm", "-q", "ours");
        _git.WriteFile("theirs", "changed\n");
        _git.WriteFile("both", "ours\n");
        Commit("new", "ours\n");
        _git.TryRun("merge", "other");

        var kinds = _git.CheckStatus().Entries.ToDictionary(e => e.Path.ToString(), e => e.Conflict);
        Assert.Equal(GitConflictKind.BothModified, kinds["both"]);
        Assert.Equal(GitConflictKind.BothAdded, kinds["new"]);
        Assert.Equal(GitConflictKind.DeletedByUs, kinds["ours"]);
        Assert.Equal(GitConflictKind.DeletedByThem, kinds["theirs"]);
        Assert.Equal(GitConflictKind.BothDeleted, kinds["renamed"]);
        Assert.Equal(GitConflictKind.AddedByUs, kinds["renamed-ours"]);
        Assert.Equal(GitConflictKind.AddedByThem, kinds["renamed-theirs"]);
    }

    [Fact]
    public void Upstream_is_compared()
    {
        Commit("file", "1");
        _git.Git("update-ref", "refs/remotes/origin/main", "HEAD");
        _git.Git("update-ref", "refs/remotes/origin/topic", "HEAD");
        _git.Git("config", "branch.main.merge", "refs/heads/main");
        Assert.Null(_git.CheckStatus().Upstream);
        _git.Git("config", "branch.main.remote", "origin");
        Assert.Null(_git.CheckStatus().Upstream);
        _git.Git("config", "remote.origin.url", "https://example.com/r.git");
        _git.Git("config", "remote.origin.fetch", "+refs/heads/*:refs/remotes/origin/*");
        Check(0, 0);

        Commit("file", "2");
        Commit("file", "3");
        Check(2, 0);
        _git.Git("update-ref", "refs/remotes/origin/main", _git.Git("commit-tree", "-p", "HEAD~1", "-m", "theirs", "HEAD^{tree}"));
        Check(1, 1);

        // Each limit of the history is on one side.
        File.WriteAllText(Path.Join(_git.Path, ".git", "shallow"), _git.Git("rev-parse", "HEAD") + "\n");
        var upstream = _git.GetStatus().Upstream!;
        Assert.Null(upstream.AheadBy);
        Assert.NotNull(upstream.TargetId);
        File.Delete(Path.Join(_git.Path, ".git", "shallow"));

        _git.Git("update-ref", "-d", "refs/remotes/origin/main");
        Assert.Null(_git.CheckStatus().Upstream!.TargetId);

        _git.Git("config", "branch.main.merge", "refs/heads/topic");
        Check(2, 0);
        _git.Git("config", "--add", "remote.origin.fetch", "^refs/heads/topic");
        Check(2, 0);

        _git.Git("branch", "local", "HEAD~2");
        _git.Git("branch", "-q", "--set-upstream-to=local");
        Check(2, 0);
        _git.Git("checkout", "-q", "--orphan", "new");
        _git.Git("config", "branch.new.remote", ".");
        _git.Git("config", "branch.new.merge", "refs/heads/local");
        Assert.Null(_git.CheckStatus().Upstream!.AheadBy);

        void Check(int ahead, int behind)
        {
            var found = _git.CheckStatus().Upstream!;
            Assert.Equal((ahead, behind), (found.AheadBy, found.BehindBy));
        }
    }

    [Fact]
    public void Submodule_is_never_said_to_be_clean_without_being_examined()
    {
        var other = Path.Join(_git.Path, "sub");
        _git.Git("init", "-q", "sub");
        _git.Git("-C", other, "commit", "-q", "--allow-empty", "-m", "1");
        _git.Git("add", "sub");
        _git.Git("commit", "-q", "-m", "1");

        var status = _git.GetStatus();
        Assert.False(status.IsClean);
        Assert.Equal(GitFileStatus.NotExamined, Assert.Single(status.Entries).WorkingTreeStatus);
        Assert.Equal("", _git.Git("status", "--porcelain"));

        _git.Git("-C", other, "commit", "-q", "--allow-empty", "-m", "2");
        _git.Git("-C", other, "pack-refs", "--all");
        Assert.Equal(GitFileStatus.Modified, Assert.Single(_git.GetStatus().Entries).WorkingTreeStatus);
        Assert.Equal(" M sub", _git.Git("status", "--porcelain"));

        // Not initialized: nothing to examine.
        DeleteDirectory(Path.Join(other, ".git"));
        Assert.True(_git.CheckStatus().IsClean);
        File.WriteAllText(Path.Join(other, ".git"), "other");
        Assert.Throws<GitInvalidDataException>(() => _git.GetStatus());
        DeleteDirectory(other);
        Assert.Equal(GitFileStatus.Deleted, Assert.Single(_git.CheckStatus().Entries).WorkingTreeStatus);
        _git.WriteFile("sub", "file");
        Assert.Equal(GitFileStatus.TypeChanged, Assert.Single(_git.CheckStatus().Entries).WorkingTreeStatus);
    }

    [Fact]
    public void Nested_repository_is_a_single_entry()
    {
        _git.WriteFile("tracked/file", "");
        Commit("file", "");
        _git.Git("init", "-q", "nested/repo");
        _git.WriteFile("nested/repo/file", "");
        _git.WriteFile("nested/other", "");
        _git.Git("init", "-q", "tracked");
        _git.Git("init", "-q", "--bare", "bare");
        _git.WriteFile("invalid/.git", "nothing");
        _git.WriteFile("invalid/file", "");
        _git.Git("worktree", "add", "-q", "-b", "linked", "linked");
        foreach (var mode in new[] { GitUntrackedFilesMode.Normal, GitUntrackedFilesMode.All })
        {
            _git.CheckStatus(StatusSample.ReadOnly with { UntrackedFiles = mode });
            _git.CheckStatus(StatusSample.ReadOnly with { UntrackedFiles = mode, IgnoredFiles = GitIgnoredFilesMode.Traditional });
        }

        // A repository without a commit cannot replace a file.
        File.Delete(Path.Join(_git.Path, "file"));
        _git.Git("init", "-q", "file");
        Assert.Contains(_git.CheckStatus().Entries, e => e.Path == "file" && e.WorkingTreeStatus == GitFileStatus.Deleted);
        _git.Git("-C", "file", "commit", "-q", "--allow-empty", "-m", "1");
        var entry = Assert.Single(_git.GetStatus().Entries, e => e.Path == "file");
        Assert.Equal((GitFileStatus.TypeChanged, GitFileMode.Submodule), (entry.WorkingTreeStatus, entry.WorkingTreeMode));
        Assert.Contains(" T file", _git.Git("status", "--porcelain"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("lfs", GitFeature.Lfs)]
    [InlineData("other", GitFeature.ExternalFilter)]
    public void Filter_is_only_needed_for_a_file_that_changed(string name, GitFeature feature)
    {
        // The index is written later than the file: its properties are conclusive.
        _git.WriteFile("file.bin", "content");
        File.SetLastWriteTimeUtc(Path.Join(_git.Path, "file.bin"), Old);
        _git.Git("add", ".");
        Commit(".gitattributes", $"*.bin filter={name}\n");
        _git.Git("config", $"filter.{name}.clean", "cat");
        Assert.True(_git.CheckStatus().IsClean);

        foreach (var content in new[] { "Content", "longer content" })
        {
            _git.WriteFile("file.bin", content);
            Assert.Equal(feature, Assert.Throws<GitFeatureNotSupportedException>(() => _git.GetStatus(Updating)).Feature);
            var options = new GitRepositoryOptions { Lfs = GitUnsupportedFeatureBehavior.Ignore, ExternalFilters = GitUnsupportedFeatureBehavior.Ignore };
            Assert.Equal(GitFileStatus.Modified, Assert.Single(_git.GetStatus(repositoryOptions: options).Entries).WorkingTreeStatus);
        }

        _git.WriteFile("file.bin", "content");
        Assert.Throws<GitFeatureNotSupportedException>(() => _git.GetStatus());
    }

    [Fact]
    public void Lfs_pointer_is_what_Git_stores()
    {
        const string Pointer = "version https://git-lfs.github.com/spec/v1\noid sha256:00\nsize 7\n";
        _git.WriteFile("file.bin", Pointer);
        Commit(".gitattributes", "*.bin filter=lfs\n");
        _git.WriteFile("file.bin", "content");
        File.SetLastWriteTimeUtc(Path.Join(_git.Path, "file.bin"), Old);

        // The large file was checked by Git LFS, then replaced by its pointer.
        _git.OpenIndex().Change(i => i.SetStamp("file.bin", i.Find("file.bin")!.Stamp with { Size = 7 }));
        _git.WriteFile("file.bin", Pointer);
        Assert.True(_git.GetStatus().IsClean);
    }

    [Fact]
    public void Attributes_are_also_read_in_the_index()
    {
        _git.WriteFile("dir/.gitattributes", "* text\n");
        Commit("dir/file", "1\n2\n");
        _git.WriteFile("dir/file", "1\r\n2\r\n");
        Assert.True(_git.CheckStatus().IsClean);
        File.Delete(Path.Join(_git.Path, "dir", ".gitattributes"));
        Assert.Equal("dir/.gitattributes", Assert.Single(_git.CheckStatus().Entries).Path);
        _git.Git("rm", "-q", "--cached", "dir/.gitattributes");
        Assert.Equal(2, _git.CheckStatus().Entries.Count);
    }

    [Fact]
    public void Large_file_is_compared()
    {
        var content = new byte[300_000];
        new Random(1).NextBytes(content);
        var path = Path.Join(_git.Path, "large");
        File.WriteAllBytes(path, content);
        _git.Git("add", ".");
        _git.Git("commit", "-q", "-m", "1");
        File.SetLastWriteTimeUtc(path, Old);
        Assert.True(_git.CheckStatus().IsClean);
        content[^1]++;
        File.WriteAllBytes(path, content);
        Assert.False(_git.CheckStatus().IsClean);
    }

    [Fact]
    public void Compared_files_are_recorded_in_the_index()
    {
        _git.WriteFile("changed", "1");
        _git.WriteFile("recent", "1");
        Commit("touched", "1");
        _git.WriteFile("changed", "2");
        File.SetLastWriteTimeUtc(Path.Join(_git.Path, "touched"), Old);
        var before = File.ReadAllBytes(_git.GetIndexPath());

        _git.GetStatus();
        Assert.Equal(before, File.ReadAllBytes(_git.GetIndexPath()));

        // A lock is respected, and silently.
        File.WriteAllText(_git.GetIndexPath() + ".lock", "");
        _git.GetStatus(Updating);
        Assert.Equal(before, File.ReadAllBytes(_git.GetIndexPath()));
        File.Delete(_git.GetIndexPath() + ".lock");

        _git.GetStatus(Updating);
        var index = _git.OpenIndex().Read(IndexSample.Token);
        var expected = (uint)new DateTimeOffset(Old).ToUnixTimeSeconds();
        Assert.Equal(expected, index.Find("touched")!.Stamp.ModificationSeconds);
        Assert.NotEqual(expected, index.Find("recent")!.Stamp.ModificationSeconds);
        Assert.Equal("changed", _git.Git("-c", "core.checkStat=minimal", "diff", "--name-only"));
        Assert.Equal(_git.Git("rev-parse", "HEAD^{tree}"), _git.Git("write-tree"));
        _git.CheckStatus();

        // There is nothing more to record.
        before = File.ReadAllBytes(_git.GetIndexPath());
        _git.GetStatus(Updating);
        Assert.Equal(before, File.ReadAllBytes(_git.GetIndexPath()));
    }

    [Fact]
    public void Caches_of_Git_are_not_lost()
    {
        Commit("file", "1");
        _git.Git("update-index", "--force-untracked-cache");
        File.SetLastWriteTimeUtc(Path.Join(_git.Path, "file"), Old);
        var before = File.ReadAllBytes(_git.GetIndexPath());
        Assert.True(_git.GetStatus(Updating).IsClean);
        Assert.Equal(before, File.ReadAllBytes(_git.GetIndexPath()));
    }

    [Fact]
    public void Sparse_checkout_is_refused()
    {
        _git.WriteFile(".gitignore", "*.log");
        Commit("file", "1");
        _git.Git("update-index", "--skip-worktree", "file");
        File.Delete(Path.Join(_git.Path, "file"));
        Assert.True(_git.CheckStatus().IsClean);

        _git.Git("config", "core.sparseCheckout", "true");
        CheckRefused();
        _git.Git("config", "core.sparseCheckout", "false");
        _git.Git("update-index", "--skip-worktree", ".gitignore");
        CheckRefused();

        void CheckRefused() =>
            Assert.Equal(GitFeature.SparseCheckout, Assert.Throws<GitFeatureNotSupportedException>(() => _git.GetStatus()).Feature);
    }

    [Fact]
    public void Case_is_ignored_if_the_configuration_says_so()
    {
        _git.WriteFile("Dir/File", "1");
        _git.WriteFile("Dir/Other", "1");
        Commit("File", "1");
        _git.Git("config", "core.ignoreCase", "true");
        File.Move(Path.Join(_git.Path, "File"), Path.Join(_git.Path, "file"));
        Directory.Move(Path.Join(_git.Path, "Dir"), Path.Join(_git.Path, "temporary"));
        Directory.Move(Path.Join(_git.Path, "temporary"), Path.Join(_git.Path, "dir"));
        _git.WriteFile("dir/new", "1");
        _git.CheckStatus();
        _git.CheckStatus(StatusSample.ReadOnly with { UntrackedFiles = GitUntrackedFilesMode.All });
    }

    [Fact]
    public void Name_that_is_not_Unicode_is_reported()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        Commit("file", "1");
        var id = _git.Git("rev-parse", "HEAD:file");
        _git.GitWithInput([.. Encoding.ASCII.GetBytes($"100644 {id} 0\ta"), 0xFF, (byte)'\n'], "update-index", "--index-info");

        // The missing file cannot even be looked for.
        Assert.Throws<IOException>(() => _git.GetStatus());
        _git.Git("checkout-index", "-a");
        _git.Git("reset", "-q");
        Assert.Contains("Unicode", Assert.Throws<IOException>(() => _git.GetStatus()).Message, StringComparison.Ordinal);
        Assert.True(_git.GetStatus(StatusSample.ReadOnly with { UntrackedFiles = GitUntrackedFilesMode.None }).IsClean);

        // A valid name that looks the same does not hide it.
        _git.WriteFile("a\uFFFD", "");
        Assert.Throws<IOException>(() => _git.GetStatus());
        _git.Git("clean", "-q", "-f");
        _git.WriteFile("a\uFFFD", "");
        Assert.Equal("a\uFFFD", Assert.Single(_git.CheckStatus().Entries).Path);
    }

    [Fact]
    public void Link_whose_target_is_not_Unicode_is_reported()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var id = _git.GitWithInput([(byte)'a', 0xFF], "hash-object", "-w", "--stdin");
        _git.Git("update-index", "--add", "--cacheinfo", $"120000,{id},link");
        _git.Git("commit", "-q", "-m", "1");
        _git.Git("checkout-index", "-a");
        Assert.Throws<IOException>(() => _git.GetStatus());

        var path = Path.Join(_git.Path, "link");
        File.Delete(path);
        File.CreateSymbolicLink(path, "b\uFFFD");
        Assert.Equal(GitFileStatus.Modified, Assert.Single(_git.CheckStatus().Entries).WorkingTreeStatus);
    }

    [Fact]
    public void Directory_that_cannot_be_read_is_reported()
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
        {
            return;
        }

        _git.WriteFile("dir/file", "1");
        var path = Path.Join(_git.Path, "dir");
        File.SetUnixFileMode(path, UnixFileMode.None);
        try
        {
            Assert.Throws<UnauthorizedAccessException>(() => _git.GetStatus());
        }
        finally
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public void Socket_is_left_out()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        // The path of a socket is limited to about 100 bytes.
        Commit("s", "1");
        var path = Path.Join(_git.Path, "s");
        File.Delete(path);
        using var socket = new System.Net.Sockets.Socket(
            System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified);
        socket.Bind(new System.Net.Sockets.UnixDomainSocketEndPoint(path));
        Assert.Equal(GitFileStatus.Modified, Assert.Single(_git.GetStatus().Entries).WorkingTreeStatus);
        _git.Git("rm", "-q", "--cached", "s");
        _git.CheckStatus();
    }

    [Theory]
    [InlineData("+refs/heads/*:refs/remotes/../../x/*")]
    [InlineData("+refs/heads/*:refs/remotes/origin")]
    public void Invalid_rule_of_the_upstream_remote_is_refused(string rule)
    {
        Commit("file", "1");
        _git.Git("config", "branch.main.remote", "origin");
        _git.Git("config", "branch.main.merge", "refs/heads/main");
        _git.Git("config", "remote.origin.url", "https://example.com/r.git");
        _git.Git("config", "remote.origin.fetch", rule);
        Assert.NotEqual(0, _git.TryRun("status").ExitCode);
        Assert.Throws<GitInvalidDataException>(() => _git.GetStatus());
    }

    [Theory]
    [InlineData("origin")]
    [InlineData(".")]
    public void Invalid_name_of_the_upstream_branch_is_refused(string remote)
    {
        Commit("file", "1");
        _git.Git("config", "branch.main.remote", remote);
        _git.Git("config", "branch.main.merge", "refs/heads/../../x");
        _git.Git("config", "remote.origin.fetch", "+refs/heads/*:refs/remotes/origin/*");
        Assert.Throws<GitInvalidDataException>(() => _git.GetStatus());
    }

    [Fact]
    public void Rule_for_an_object_does_not_prevent_the_status()
    {
        Commit("file", "1");
        _git.Git("update-ref", "refs/remotes/origin/main", "HEAD");
        _git.Git("config", "branch.main.remote", "origin");
        _git.Git("config", "branch.main.merge", "refs/heads/main");
        _git.Git("config", "remote.origin.url", "https://example.com/r.git");
        _git.Git("config", "remote.origin.fetch", $"{_git.Git("rev-parse", "HEAD")}:refs/heads/object");
        _git.Git("config", "--add", "remote.origin.fetch", "+refs/heads/*:refs/remotes/origin/*");
        Assert.Equal(0, _git.CheckStatus().Upstream!.AheadBy);
    }

    [Fact]
    public void Large_binary_file_is_not_loaded_to_look_for_line_endings()
    {
        _git.Git("config", "core.autocrlf", "true");
        var content = new byte[16 * 1024 * 1024];
        "text\r\n"u8.CopyTo(content);
        content[^1] = 1;
        var path = Path.Join(_git.Path, "large");
        File.WriteAllBytes(path, content);
        _git.Git("-c", "core.compression=1", "add", ".");
        _git.Git("commit", "-q", "-m", "1");
        File.SetLastWriteTimeUtc(path, Old);

        var repository = _git.Open();
        using var objects = repository.OpenObjectStore();
        var index = _git.OpenIndex().Read(IndexSample.Token);
        var comparer = new WorkingTreeComparer(repository, objects, index, () => null);
        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(GitFileStatus.Unchanged, comparer.Compare(index.Entries[0], IndexSample.Token).Status);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 4 * 1024 * 1024);
    }

    [Fact]
    public void Line_endings_after_a_binary_beginning_are_converted_if_an_attribute_requires_it()
    {
        _git.WriteFile(".gitattributes", "f text\n");
        _git.WriteFile("f", "a\0b\r" + new string('x', 200_000) + "\n");
        _git.Git("add", ".");
        _git.Git("commit", "-q", "-m", "1");
        _git.WriteFile("f", "a\0b\r" + new string('x', 200_000) + "\r\n");
        _git.Git("update-index", "-q", "--refresh");
        Assert.True(_git.GetStatus().IsClean);
    }

    [Fact]
    public void Comparison_of_a_large_text_can_be_canceled()
    {
        _git.Git("config", "core.autocrlf", "true");
        _git.Git("config", "core.safecrlf", "false");
        var path = Path.Join(_git.Path, "large");
        File.WriteAllText(path, string.Concat(Enumerable.Repeat("a line\r\n", 100_000)));
        _git.Git("add", ".");
        File.SetLastWriteTimeUtc(path, Old);
        Assert.Equal(GitFileStatus.Unchanged, Assert.Single(_git.GetStatus().Entries).WorkingTreeStatus);

        using var source = new CancellationTokenSource();
        var repository = _git.Open();
        using var objects = repository.OpenObjectStore();
        var index = _git.OpenIndex().Read(IndexSample.Token);
        var comparer = new WorkingTreeComparer(repository, objects, index, () => null);
        source.Cancel();
        Assert.Throws<OperationCanceledException>(() => comparer.Compare(index.Entries[0], source.Token));
    }

    [Theory]
    [InlineData("lfs")]
    [InlineData("other")]
    public void File_whose_filter_is_ignored_is_not_recorded_in_the_index(string name)
    {
        _git.WriteFile("file.bin", "content");
        Commit("file.txt", "content");
        Commit(".gitattributes", $"*.bin filter={name}\n");
        _git.Git("config", $"filter.{name}.clean", "cat");
        File.SetLastWriteTimeUtc(Path.Join(_git.Path, "file.bin"), Old);
        File.SetLastWriteTimeUtc(Path.Join(_git.Path, "file.txt"), Old);

        var options = new GitRepositoryOptions { Lfs = GitUnsupportedFeatureBehavior.Ignore, ExternalFilters = GitUnsupportedFeatureBehavior.Ignore };
        Assert.True(_git.GetStatus(Updating, options).IsClean);
        var index = _git.OpenIndex().Read(IndexSample.Token);
        var recorded = (uint)new DateTimeOffset(Old).ToUnixTimeSeconds();
        Assert.Equal(recorded, index.Find("file.txt")!.Stamp.ModificationSeconds);
        Assert.NotEqual(recorded, index.Find("file.bin")!.Stamp.ModificationSeconds);
    }

    [Fact]
    public void Path_that_is_too_long_for_the_system_is_an_error()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        Commit("file", "1");
        _git.Git("update-index", "--add", "--cacheinfo", $"100644,{_git.Git("rev-parse", "HEAD:file")},{new string('a', 300)}");
        Assert.ThrowsAny<IOException>(() => _git.GetStatus());

        // The parents of a longer path do not exist: there is nothing to read.
        _git.Git("reset", "-q");
        _git.Git("update-index", "--add", "--cacheinfo", $"100644,{_git.Git("rev-parse", "HEAD:file")},{string.Concat(Enumerable.Repeat("directory/", 600))}file");
        Assert.Equal(GitFileStatus.Deleted, Assert.Single(_git.GetStatus().Entries).WorkingTreeStatus);
    }

    private static void DeleteDirectory(string path)
    {
        foreach (var file in new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories))
        {
            file.IsReadOnly = false;
        }

        Directory.Delete(path, recursive: true);
    }

    private void Commit(string path, string content)
    {
        _git.WriteFile(path, content);
        _git.Git("add", ".");
        _git.Git("commit", "-q", "-m", path);
    }
}
