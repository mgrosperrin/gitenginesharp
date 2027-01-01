using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.Committing;

public sealed class CommitTests : IDisposable
{
    private static readonly GitCommitOptions Amend = new() { Amends = true };
    private static readonly GitCommitOptions Empty = new() { AllowsEmpty = true };

    private readonly TwinRepositories _twin = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Commits_are_those_of_Git()
    {
        Assert.False(await _twin.CommitAsync("nothing"));
        Assert.False(await _twin.CommitAsync("no commit", Amend));
        _twin.Write("a", "one\n");
        _twin.Write("dir/b", "one\n");
        _twin.Git("add", "-A");
        Assert.False(await _twin.CommitAsync(null));
        Assert.True(await _twin.CommitAsync("one"));
        Assert.False(await _twin.CommitAsync("nothing"));
        Assert.True(await _twin.CommitAsync("  empty\nsecond line  \n\n\nend", Empty));
        _twin.Write("a", "two\n");
        _twin.Git("add", "-A");
        Assert.True(await _twin.CommitAsync(null, Amend));
        Assert.True(await _twin.CommitAsync("other message", Amend));

        _twin.Git("checkout", "-q", "--detach");
        _twin.Write("a", "three\n");
        _twin.Git("add", "-A");
        Assert.True(await _twin.CommitAsync("detached"));

        _twin.Git("checkout", "-q", "--orphan", "new/branch");
        Assert.True(await _twin.CommitAsync("orphan"));
        Assert.Equal(_twin.Theirs.Git("reflog", "show", "new/branch"), _twin.Mine.Git("reflog", "show", "new/branch"));

        // An amendment that no longer changes anything.
        _twin.Git("checkout", "-q", "-f", "main");
        _twin.Git("commit", "-q", "--allow-empty", "-m", "empty");
        Assert.False(await _twin.CommitAsync(null, Amend));
        _twin.Mine.Git("fsck", "--strict");
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("whitespace", null)]
    [InlineData("scissors", null)]
    [InlineData("strip", null)]
    [InlineData("strip", ";")]
    [InlineData("strip", "auto")]
    [InlineData("verbatim", null)]
    [InlineData("unknown", null)]
    public async Task Messages_are_cleaned_up_like_Git(string? cleanup, string? marker)
    {
        if (cleanup is not null)
        {
            _twin.Configure("commit.cleanup", cleanup);
        }

        if (marker is not null)
        {
            _twin.Configure("core.commentChar", marker);
        }

        foreach (var message in new[]
        {
            "one", "\n\n one \t\r\n\n\n\ntwo\n\n", "a\n#b\n\n;c\n#d\n\n\ne", "#only", " \n\t\n", "", "\nSigned-off-by: A <a@x>\n", "a\n# ------------------------ >8 ------------------------\nb",
            "\u00e9\u00a0\n\u2028", " #x\n", "a\n\n#\n\nb",
        })
        {
            // Git 2.53 and later also remove the line that would end the message in an editor, but only with this deprecated value.
            if (marker != "auto" || !message.Contains(">8", StringComparison.Ordinal))
            {
                await _twin.CommitAsync(message, Empty);
            }
        }
    }

    [Fact]
    public async Task Index_stays_locked_until_the_branch_has_moved()
    {
        _twin.Git("config", "core.filesRefLockTimeout", "60000");
        _twin.Reopen();
        _twin.Write("f", "1");
        _twin.Git("add", "f");
        var directory = Path.Join(_twin.Mine.Path, ".git");
        var branchLock = Path.Join(directory, "refs", "heads", "main.lock");
        await File.WriteAllTextAsync(branchLock, "", Token);
        var commit = Task.Run(() => _twin.Repository.CommitAsync("m", cancellationToken: Token), Token);
        var message = Path.Join(directory, "COMMIT_EDITMSG");
        while (!File.Exists(message) && !commit.IsCompleted)
        {
            await Task.Delay(10, Token);
        }

        Assert.True(File.Exists(Path.Join(directory, "index.lock")));
        File.Delete(branchLock);
        await commit;
        Assert.False(File.Exists(Path.Join(directory, "index.lock")));
    }

    [Fact]
    public async Task Identities_come_from_the_options_then_the_environment()
    {
        var date = new DateTimeOffset(2020, 2, 3, 4, 5, 6, TimeSpan.FromHours(-3));
        var options = new GitCommitOptions { AllowsEmpty = true, Author = new GitIdentity("X", "x@x", date), Committer = new GitIdentity("Y", "y@x", date) };
        var commit = await _twin.Repository.CommitAsync("one", options, Token);
        Assert.Equal(("X", "Y"), (commit.Author.Name, commit.Committer.Name));

        // The author of the amended commit is kept.
        commit = await _twin.Repository.CommitAsync("two", new GitCommitOptions { AllowsEmpty = true, Amends = true }, Token);
        Assert.Equal(("X", date, "Committer"), (commit.Author.Name, commit.Author.When, commit.Committer.Name));
        commit = await _twin.Repository.CommitAsync("three", Empty, Token);
        Assert.Equal("Author", commit.Author.Name);
        Assert.Equal(commit.Id.ToString(), _twin.Mine.Git("rev-parse", "main"));
    }

    [Fact]
    public async Task Unknown_identity_is_an_error()
    {
        var git = _twin.Mine;
        git.Git("config", "user.useConfigOnly", "true");
        git.Environment["GIT_AUTHOR_NAME"] = " ";
        _twin.Reopen();
        await Assert.ThrowsAsync<GitException>(() => _twin.Repository.CommitAsync("m", Empty, Token));
        Assert.Empty(git.Git("for-each-ref"));
    }

    [Fact]
    public async Task Message_that_cannot_be_stored_is_refused()
    {
        foreach (var message in new[] { "a\0b", "\ud800" })
        {
            await Assert.ThrowsAnyAsync<ArgumentException>(() => _twin.Repository.CommitAsync(message, Empty, Token));
        }
    }

    [Theory]
    [InlineData("--no-ff")]
    [InlineData("--ff")]
    public async Task Merge_is_finished_like_Git(string mode)
    {
        CreateBranches();
        _twin.Git("merge", "-q", "--no-commit", mode, "side", "other");
        Assert.False(await _twin.CommitAsync(null, Amend));
        Assert.True(await _twin.CommitAsync(null));
        Assert.Equal(3, _twin.Repository.ReadCommit(_twin.Repository.Head.TargetId!.Value, Token).ParentIds.Count);
        Assert.True(await _twin.CommitAsync("amended", Amend));
    }

    [Fact]
    public async Task Conflict_prevents_a_commit_until_it_is_resolved()
    {
        CreateBranches();
        _twin.Write("side", "conflict\n");
        _twin.Git("add", "-A");
        _twin.Git("commit", "-q", "-m", "conflict");
        _twin.Git("merge", "-q", "side");
        Assert.False(await _twin.CommitAsync("m"));
        _twin.Write("side", "resolved\n");
        Assert.True(await _twin.AddAsync(null, "side"));
        Assert.True(await _twin.CommitAsync(null));
        Assert.Contains("# Conflicts", _twin.Mine.Git("log", "-1", "--format=%B"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Merge_that_changes_nothing_is_accepted()
    {
        CreateBranches();
        _twin.Git("merge", "-q", "--no-commit", "-s", "ours", "side");
        Assert.True(await _twin.CommitAsync("ours"));
    }

    [Theory]
    [InlineData("signed", true)]
    [InlineData("unsigned", false)]
    public async Task Signature_of_a_merged_tag_is_kept(string name, bool isKept)
    {
        CreateBranches();
        foreach (var git in new[] { _twin.Mine, _twin.Theirs })
        {
            var signature = isKept ? "-----BEGIN PGP SIGNATURE-----\n\nabc\n-----END PGP SIGNATURE-----\n" : "";
            var tag = $"object {git.Git("rev-parse", "side")}\ntype commit\ntag {name}\ntagger T <t@x> 1700000000 +0100\n\nmessage\n{signature}";
            git.Git("update-ref", $"refs/tags/{name}", git.GitWithInput(System.Text.Encoding.UTF8.GetBytes(tag), "hash-object", "-t", "tag", "-w", "--stdin"));
        }

        _twin.Git("merge", "-q", "--no-commit", "--no-ff", name);
        Assert.True(await _twin.CommitAsync("merge"));
        Assert.Equal(isKept, _twin.Mine.Git("cat-file", "commit", "HEAD").Contains("mergetag object", StringComparison.Ordinal));

        // An amendment keeps the header.
        Assert.True(await _twin.CommitAsync("amended", Amend));
    }

    [Fact]
    public async Task Squash_cherry_pick_and_revert_are_finished_like_Git()
    {
        CreateBranches();
        _twin.Git("merge", "-q", "--squash", "side");
        Assert.True(await _twin.CommitAsync(null));

        _twin.Theirs.Environment["GIT_AUTHOR_NAME"] = _twin.Mine.Environment["GIT_AUTHOR_NAME"] = "Picker";
        _twin.Reopen();
        _twin.Write("other", "conflict\n");
        _twin.Git("add", "-A");
        _twin.Git("commit", "-q", "-m", "conflict");
        _twin.Git("cherry-pick", "other");
        Assert.False(await _twin.CommitAsync(null));
        Assert.False(await _twin.CommitAsync("m", Amend));
        _twin.Write("other", "resolved\n");
        Assert.True(await _twin.AddAsync(null, "other"));
        Assert.True(await _twin.CommitAsync(null));
        Assert.Equal("Author", _twin.Mine.Git("log", "-1", "--format=%an"));

        _twin.Git("revert", "--no-commit", "HEAD");
        Assert.True(await _twin.CommitAsync("revert"));
        _twin.Write("other", "again\n");
        _twin.Git("add", "-A");
        _twin.Git("commit", "-q", "-m", "again");
        _twin.Git("revert", "HEAD~1", "HEAD~2");
        _twin.Write("other", "resolved again\n");
        Assert.True(await _twin.AddAsync(null, "other"));
        Assert.True(await _twin.CommitAsync(null));
    }

    [Fact]
    public async Task Amendment_keeps_the_unknown_headers_but_not_the_signature()
    {
        _twin.Git("commit", "-q", "--allow-empty", "-m", "one");
        foreach (var git in new[] { _twin.Mine, _twin.Theirs })
        {
            var tree = git.Git("rev-parse", "HEAD^{tree}");
            var content = $"tree {tree}\nauthor A <a@x> 1600000000 +0000\ncommitter C <c@x> 1600000000 +0000\nencoding ISO-8859-1\n"
                + "gpgsig -----BEGIN PGP SIGNATURE-----\n abc\n -----END PGP SIGNATURE-----\ncustom first\n second\n  third\nempty \n\nm\u00e9ssage\n";
            var id = git.GitWithInput(System.Text.Encoding.Latin1.GetBytes(content), "hash-object", "-t", "commit", "-w", "--stdin", "--literally");
            git.Git("update-ref", "refs/heads/main", id);
        }

        _twin.Write("a", "one\n");
        _twin.Git("add", "-A");
        Assert.True(await _twin.CommitAsync(null, Amend));
        Assert.Contains("custom first\n second\n  third\n", _twin.Mine.Git("cat-file", "commit", "HEAD"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Branch_moved_by_another_program_is_left_as_it_is()
    {
        _twin.Git("commit", "-q", "--allow-empty", "-m", "one");
        var path = Path.Join(_twin.Mine.Path, ".git", "refs", "heads", "main.lock");
        await File.WriteAllTextAsync(path, "", Token);
        var before = _twin.Mine.Git("rev-parse", "main");
        await Assert.ThrowsAsync<GitLockedException>(() => _twin.Repository.CommitAsync("m", Empty, Token));
        File.Delete(path);
        Assert.Equal(before, _twin.Mine.Git("rev-parse", "main"));
    }

    [Theory]
    [InlineData("MERGE_HEAD", "nonsense\n")]
    [InlineData("MERGE_HEAD", "0123\n")]
    [InlineData("CHERRY_PICK_HEAD", "\0\u00ff")]
    [InlineData("MERGE_HEAD", "1234567890123456789012345678901234567890\n")]
    public async Task Corrupted_state_is_an_error(string name, string content)
    {
        _twin.Git("commit", "-q", "--allow-empty", "-m", "one");
        await File.WriteAllTextAsync(Path.Join(_twin.Mine.Path, ".git", name), content, Token);
        var before = _twin.Mine.Git("rev-parse", "main");
        await Assert.ThrowsAnyAsync<GitException>(() => _twin.Repository.CommitAsync("m", Empty, Token));
        Assert.Equal(before, _twin.Mine.Git("rev-parse", "main"));
    }

    [Fact]
    public async Task Random_state_files_never_give_an_unexpected_error()
    {
        _twin.Git("commit", "-q", "--allow-empty", "-m", "one");
        var head = _twin.Mine.Git("rev-parse", "main");
        var random = new Random(1);
        string[] parts = [head, "\n", "\r\n", "#", "\0", "no-ff", "Signed-off-by: ", "\u00ff", " ", "a"];
        for (var i = 0; i < 200; i++)
        {
            foreach (var name in new[] { "MERGE_HEAD", "MERGE_MSG", "MERGE_MODE", "CHERRY_PICK_HEAD", "SQUASH_MSG" })
            {
                var path = Path.Join(_twin.Mine.Path, ".git", name);
                File.Delete(path);
                if (random.Next(3) == 0)
                {
                    var text = string.Concat(Enumerable.Range(0, random.Next(4)).Select(_ => parts[random.Next(parts.Length)]));
                    await File.WriteAllBytesAsync(path, System.Text.Encoding.Latin1.GetBytes(text), Token);
                }
            }

            if (await Record.ExceptionAsync(() => _twin.Repository.CommitAsync(options: Empty, cancellationToken: Token)) is { } error)
            {
                Assert.IsType<GitException>(error, exactMatch: false);
            }
        }

        _twin.Mine.Git("fsck", "--strict");
    }

    public void Dispose() => _twin.Dispose();

    /// <summary>Creates the branches "side" and "other", which add a file of the same name, and gives "main" a commit of its own.</summary>
    private void CreateBranches()
    {
        _twin.Write("a", "one\n");
        _twin.Git("add", "-A");
        _twin.Git("commit", "-q", "-m", "one");
        foreach (var name in new[] { "side", "other" })
        {
            _twin.Git("checkout", "-q", "-b", name, "main");
            _twin.Write(name, $"{name}\n");
            _twin.Git("add", "-A");
            _twin.Git("commit", "-q", "-m", name);
        }

        _twin.Git("checkout", "-q", "main");
        _twin.Write("b", "main\n");
        _twin.Git("add", "-A");
        _twin.Git("commit", "-q", "-m", "two");
    }
}
