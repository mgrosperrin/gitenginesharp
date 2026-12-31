using GitEngineSharp.References;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.References;

public sealed class ReferenceTransactionTests : IDisposable
{
    private readonly ReferenceSample _sample = new();

    private ObjectId A => _sample.Ids[0];

    private ObjectId B => _sample.Ids[1];

    private ObjectId C => _sample.Ids[2];

    /// <summary>The same changes, made by Git and by this library on two copies of a repository, must give the same files.</summary>
    /// <param name="commands">The commands of "git update-ref --stdin" separated by ";", or "symbolic name target" or "pack".</param>
    [Theory]
    [InlineData("update refs/heads/main A")]
    [InlineData("update refs/heads/main A B")]
    [InlineData("update refs/heads/main A C")]
    [InlineData("update refs/heads/main C")]
    [InlineData("update HEAD A C")]
    [InlineData("update HEAD C")]
    [InlineData("option no-deref;update HEAD A;update refs/heads/main B;update HEAD C")]
    [InlineData("option no-deref;update HEAD C C")]
    [InlineData("create refs/heads/new/x/y A;create refs/tags/t A;create refs/remotes/o/m A;create refs/notes/n A;create refs/other A")]
    [InlineData("create refs/heads/main A")]
    [InlineData("create refs/heads/x/y A;delete refs/heads/x/y;create refs/heads/x B")]
    [InlineData("create refs/heads/x/y A;pack;create refs/heads/x B")]
    [InlineData("create refs/heads/x/y A;create refs/heads/x B")]
    [InlineData("create refs/heads/main/z A")]
    [InlineData("pack;create refs/heads/main/z A")]
    [InlineData("pack;update refs/heads/main A C")]
    [InlineData("create refs/heads/x/y A;pack;delete refs/heads/x/y A;delete refs/heads/main")]
    [InlineData("create refs/heads/x/y A;pack;update refs/heads/x/y B A;delete refs/heads/x/y A")]
    [InlineData("create refs/heads/x/y A;pack;update refs/heads/x/y B A;delete refs/heads/x/y B")]
    [InlineData("delete refs/heads/none")]
    [InlineData("delete refs/heads/none A")]
    [InlineData("delete HEAD;delete HEAD;create HEAD B")]
    [InlineData("symbolic refs/heads/s refs/heads/main;update refs/heads/s A;delete refs/heads/s")]
    [InlineData("symbolic refs/heads/s refs/heads/main;option no-deref;update refs/heads/s A C")]
    [InlineData("symbolic refs/heads/s refs/heads/main;option no-deref;delete refs/heads/s C")]
    [InlineData("symbolic refs/heads/s refs/heads/new/x;create refs/heads/s B")]
    [InlineData("symbolic HEAD refs/heads/other;create HEAD B;symbolic HEAD refs/heads/main;symbolic HEAD refs/heads/none")]
    [InlineData("update ORIG_HEAD A;update ORIG_HEAD B;delete ORIG_HEAD")]
    [InlineData("update refs/heads/main A;pack;update refs/heads/main A;update refs/heads/main B")]
    public void Changes_are_the_same_as_with_Git(string commands)
    {
        foreach (var logs in new[] { null, "always", "false" })
        {
            using var theirs = new ReferenceSample();
            using var mine = new ReferenceSample();
            if (logs is not null)
            {
                theirs.Configure("core.logAllRefUpdates", logs);
                mine.Configure("core.logAllRefUpdates", logs);
            }

            var followsSymbolic = true;
            foreach (var command in commands.Split(';'))
            {
                var parts = command.Split(' ');
                if (parts[0] == "option")
                {
                    followsSymbolic = false;
                    continue;
                }

                var isAccepted = RunGit(theirs.Git, parts, followsSymbolic);
                var state = mine.GetState();
                if (parts[0] == "pack")
                {
                    RunGit(mine.Git, parts, followsSymbolic);
                }
                else if (isAccepted)
                {
                    mine.Store.Update([CreateUpdate(parts, followsSymbolic)], TestContext.Current.CancellationToken);
                }
                else
                {
                    Assert.ThrowsAny<GitException>(() => mine.Store.Update([CreateUpdate(parts, followsSymbolic)], TestContext.Current.CancellationToken));
                    Assert.Equal(state, mine.GetState());

                    // Git can leave empty directories.
                    Assert.Equal(theirs.GetState().Where(f => f.Value != "directory"), state.Where(f => f.Value != "directory"));
                    continue;
                }

                Assert.Equal(theirs.GetState(), mine.GetState());
            }

            Assert.Empty(mine.Git.GetFsckErrors());
        }
    }

    [Fact]
    public void Several_changes_are_made_together()
    {
        Create("refs/heads/a/b", A);
        Create("refs/heads/c", A);
        _sample.Git.Git("pack-refs", "--all");
        Update(
            new ReferenceUpdate("refs/heads/a/b", null) { Expected = ReferenceValue.To(A) },
            new ReferenceUpdate("refs/heads/c", ReferenceValue.To(B)) { Expected = ReferenceValue.To(A) },
            new ReferenceUpdate("HEAD", ReferenceValue.To("refs/heads/new")) { Expected = ReferenceValue.To("refs/heads/main"), Message = "switch" },
            new ReferenceUpdate("refs/heads/new", ReferenceValue.To(B)) { Expected = ReferenceValue.To(ObjectId.Null(GitHashAlgorithm.Sha1)), Message = "new\n" });

        Assert.Equal($"{B} HEAD\n{B} refs/heads/c\n{C} refs/heads/main\n{B} refs/heads/new", _sample.Git.Git("show-ref", "--head"));
        Assert.Equal("refs/heads/new", _sample.Git.Git("symbolic-ref", "HEAD"));
        Assert.Equal("HEAD@{0} switch", _sample.Git.Git("reflog", "-1", "--format=%gd %gs"));
        Assert.Equal("new@{0} new", _sample.Git.Git("reflog", "--format=%gd %gs", "new"));
        Assert.Equal("new", _sample.Git.Git("branch", "--show-current"));
        _sample.Git.Git("fsck", "--strict");
        CheckNoLock();
    }

    [Fact]
    public void Nothing_changes_if_one_change_is_refused()
    {
        Create("refs/heads/x/y", A);
        _sample.Git.Git("pack-refs", "--all");
        Create("refs/heads/loose", A);
        var state = _sample.GetState();
        ReferenceUpdate[] refused =
        [
            new("refs/heads/loose", ReferenceValue.To(C)) { Expected = ReferenceValue.To(B) },
            new("refs/heads/loose", null) { Expected = ReferenceValue.To(ObjectId.Null(GitHashAlgorithm.Sha1)) },
            new("refs/heads/none", ReferenceValue.To(C)) { Expected = ReferenceValue.To(B) },
            new("HEAD", ReferenceValue.To("refs/heads/loose")) { Expected = ReferenceValue.To("refs/heads/other") },
            new("refs/heads/x", ReferenceValue.To(A)),
            new("refs/heads/loose/z", ReferenceValue.To(A)),
            new("refs/heads/x/y/z", ReferenceValue.To(A)),
            new("refs/heads/added", ReferenceValue.To(A)),
            new("refs/heads/added/z", ReferenceValue.To(A)),
            new("HEAD", ReferenceValue.To(A)),
        ];
        foreach (var update in refused)
        {
            Assert.ThrowsAny<GitException>(() => Update(
                new("refs/heads/added", ReferenceValue.To(A)),
                new("refs/heads/deep/er/added", ReferenceValue.To(A)),
                new("refs/heads/x/y", null),
                new("refs/heads/main", ReferenceValue.To(A)),
                update));
            Assert.Equal(state, _sample.GetState());
        }
    }

    [Fact]
    public void Invalid_arguments_are_refused()
    {
        var state = _sample.GetState();
        ReferenceUpdate[] refused =
        [
            new("refs/heads/a..b", ReferenceValue.To(A)),
            new("../config", ReferenceValue.To(A)),
            new("CONFIG", ReferenceValue.To(A)),
            new("main", ReferenceValue.To(A)),
            new("FETCH_HEAD", ReferenceValue.To(A)),
            new("worktrees/../HEAD", ReferenceValue.To(A)),
            new("refs/heads/a", ReferenceValue.To(ObjectId.Null(GitHashAlgorithm.Sha1))),
            new("refs/heads/a", ReferenceValue.To(ObjectId.Null(GitHashAlgorithm.Sha256))),
            new("refs/heads/a", ReferenceValue.To("x y")),
            new("refs/heads/a", ReferenceValue.To(A)) { Message = "\0" },
            new("HEAD", ReferenceValue.To("ORIG_HEAD")),
            new("main-worktree/HEAD", ReferenceValue.To("ORIG_HEAD")),
        ];
        foreach (var update in refused)
        {
            Assert.Throws<ArgumentException>(() => Update(update));
        }

        Assert.Equal(state, _sample.GetState());
    }

    [Fact]
    public void Head_cannot_be_deleted()
    {
        _sample.Git.Git("worktree", "add", "-q", "--detach", "../other");
        CheckRefused("HEAD", followsSymbolic: false);
        CheckRefused("main-worktree/HEAD", followsSymbolic: false);
        CheckRefused("worktrees/other/HEAD", followsSymbolic: true);

        _sample.Git.Git("checkout", "-q", "--detach");
        CheckRefused("HEAD", followsSymbolic: true);
        CheckRefused("main-worktree/HEAD", followsSymbolic: true);

        // The target of "HEAD" is also checked in another worktree.
        Assert.Throws<ArgumentException>(() => Update(new ReferenceUpdate("worktrees/other/HEAD", ReferenceValue.To("ORIG_HEAD"))));

        void CheckRefused(string name, bool followsSymbolic)
        {
            var state = _sample.GetState();
            Assert.Throws<GitException>(() => Update(new ReferenceUpdate(name, null) { FollowsSymbolic = followsSymbolic }));
            Assert.Equal(state, _sample.GetState());
        }
    }

    [Fact]
    public void Branch_can_be_changed_through_the_full_name_of_head()
    {
        Update(new ReferenceUpdate("main-worktree/HEAD", ReferenceValue.To(A)) { Message = "m" });
        Assert.Equal(A.ToString(), _sample.Git.Git("rev-parse", "refs/heads/main"));
        Assert.Equal("m", _sample.Store.ReadLog("HEAD").First().Message);
        CheckNoLock();
    }

    [Fact]
    public void Missing_worktree_is_not_created()
    {
        foreach (var name in new[] { "worktrees/nope/HEAD", "worktrees/nope/refs/bisect/bad" })
        {
            Assert.Throws<GitException>(() => Update(new ReferenceUpdate(name, ReferenceValue.To(A))));
        }

        Assert.False(Directory.Exists(Path.Join(_sample.GitDirectory, "worktrees")));
    }

    [Fact]
    public void Packed_references_are_read_again_before_they_are_rewritten()
    {
        var path = Path.Join(_sample.GitDirectory, "packed-refs");
        var date = DateTime.UtcNow.AddHours(-1);
        Write("x");
        Assert.NotNull(_sample.Store.Find("refs/tags/x"));

        // Neither the length nor the date shows the change.
        Write("y");
        Update(new ReferenceUpdate("refs/tags/d", null));
        Assert.Equal($"{A} refs/tags/y\n", File.ReadAllText(path));

        void Write(string name)
        {
            File.WriteAllText(path, $"{A} refs/tags/d\n{A} refs/tags/{name}\n");
            File.SetLastWriteTimeUtc(path, date);
        }
    }

    [Theory]
    [InlineData("refs/heads/main.lock")]
    [InlineData("HEAD.lock")]
    [InlineData("packed-refs.lock")]
    public void Locks_of_other_programs_are_respected(string name)
    {
        _sample.Configure("core.filesRefLockTimeout", "20");
        _sample.Configure("core.packedRefsTimeout", "20");
        _sample.Write(name, "");
        var state = _sample.GetState();
        var update = new ReferenceUpdate("refs/heads/main", null);
        Assert.Throws<GitLockedException>(() => Update(update));
        Assert.Equal(state, _sample.GetState());

        // Waiting is long enough if the lock is released, and can be cancelled.
        _sample.Configure("core.filesRefLockTimeout", "-1");
        _sample.Configure("core.packedRefsTimeout", "-1");
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        Assert.ThrowsAny<OperationCanceledException>(() => _sample.Store.Update([update], cancellation.Token));
        Assert.Equal(state, _sample.GetState());
        using var timer = new Timer(_ => File.Delete(Path.Join(_sample.GitDirectory, name)), null, 50, Timeout.Infinite);
        Update(update);
        Assert.Null(_sample.Store.Find("refs/heads/main"));
        CheckNoLock();
    }

    [Fact]
    public void Empty_directories_do_not_prevent_a_change()
    {
        Create("refs/heads/p", A);
        _sample.Git.Git("pack-refs", "--all");
        foreach (var name in new[] { "p", "new" })
        {
            Directory.CreateDirectory(Path.Join(_sample.GitDirectory, "refs", "heads", name, "x", "y"));
            Update(new ReferenceUpdate($"refs/heads/{name}", ReferenceValue.To(B)));
            Assert.Equal(B.ToString(), _sample.Git.Git("rev-parse", $"refs/heads/{name}"));
        }

        _sample.Write("logs/refs/heads/logged/x", "");
        var state = _sample.GetState();
        Assert.Throws<GitException>(() => Update(new ReferenceUpdate("refs/heads/logged", ReferenceValue.To(B))));
        Assert.Equal(state, _sample.GetState());
    }

    [Theory]
    [InlineData("group", "all")]
    [InlineData("0640", "committed")]
    public void Files_have_the_permissions_of_Git(string sharing, string hardening)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var theirs = new ReferenceSample();
        foreach (var sample in new[] { theirs, _sample })
        {
            sample.Git.Git("branch", "packed");
            sample.Git.Git("pack-refs", "--all");
            sample.Configure("core.fsync", hardening);
            sample.Configure("core.sharedRepository", sharing);
        }

        theirs.Git.Git("update-ref", "refs/heads/a/b", A.ToString());
        theirs.Git.Git("update-ref", "-d", "refs/heads/packed");
        Create("refs/heads/a/b", A);
        Update(new ReferenceUpdate("refs/heads/packed", null));
        foreach (var name in new[] { "refs/heads/a", "refs/heads/a/b", "logs/refs/heads/a", "logs/refs/heads/a/b", "packed-refs" })
        {
            Assert.Equal((name, File.GetUnixFileMode(Path.Join(theirs.GitDirectory, name))), (name, File.GetUnixFileMode(Path.Join(_sample.GitDirectory, name))));
        }
    }

    [Fact]
    public void Linked_packed_references_are_replaced_at_their_place()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Create("refs/heads/p", A);
        _sample.Git.Git("pack-refs", "--all");
        var path = Path.Join(_sample.GitDirectory, "packed-refs");
        var target = Path.Join(_sample.Git.Root, "target");
        File.Move(path, target);
        File.CreateSymbolicLink(path, target);
        Update(new ReferenceUpdate("refs/heads/p", null));
        Assert.Equal(target, new FileInfo(path).LinkTarget);
        Assert.DoesNotContain("refs/heads/p\n", File.ReadAllText(target), StringComparison.Ordinal);
        Assert.Contains("refs/heads/main\n", File.ReadAllText(target), StringComparison.Ordinal);
    }

    public void Dispose() => _sample.Dispose();

    private static string GetMessage(string[] parts) => $" {string.Join('\n', parts.Take(2))}\t \r\n\n";

    private bool RunGit(TestRepository git, string[] parts, bool followsSymbolic)
    {
        string[] options = ["-m", GetMessage(parts), .. followsSymbolic ? Array.Empty<string>() : ["--no-deref"]];
        string[] arguments = parts switch
        {
            ["pack"] => ["pack-refs", "--all", "--prune"],
            ["symbolic", var name, var target] => ["symbolic-ref", "-m", GetMessage(parts), name, target],
            ["delete", var name, .. var old] => ["update-ref", .. options, "-d", name, .. old.Select(o => GetId(o).ToString())],
            ["create", var name, var id] => ["update-ref", .. options, name, GetId(id).ToString(), ObjectId.Null(GitHashAlgorithm.Sha1).ToString()],
            [_, var name, .. var ids] => ["update-ref", .. options, name, .. ids.Select(o => GetId(o).ToString())],
            _ => throw new ArgumentException("Unknown command.", nameof(parts)),
        };
        return git.TryRun(arguments).ExitCode == 0;
    }

    private ReferenceUpdate CreateUpdate(string[] parts, bool followsSymbolic)
    {
        ReferenceValue? newValue = parts[0] switch
        {
            "delete" => null,
            "symbolic" => ReferenceValue.To(parts[2]),
            _ => ReferenceValue.To(GetId(parts[2])),
        };
        ReferenceValue? expected = parts switch
        {
            ["create", ..] => ReferenceValue.To(ObjectId.Null(GitHashAlgorithm.Sha1)),
            ["delete", _, var old] => ReferenceValue.To(GetId(old)),
            ["update", _, _, var old] => ReferenceValue.To(GetId(old)),
            _ => null,
        };
        return new ReferenceUpdate(parts[1], newValue) { Expected = expected, FollowsSymbolic = followsSymbolic, Message = GetMessage(parts) };
    }

    private ObjectId GetId(string name) => _sample.Ids[name[0] - 'A'];

    private void Create(string name, ObjectId id) => Update(new ReferenceUpdate(name, ReferenceValue.To(id)));

    private void Update(params ReferenceUpdate[] updates) => _sample.Store.Update(updates, TestContext.Current.CancellationToken);

    private void CheckNoLock() =>
        Assert.DoesNotContain(
        Directory.EnumerateFiles(_sample.GitDirectory, "*", SearchOption.AllDirectories),
        f => f.EndsWith(".lock", StringComparison.Ordinal) || f.EndsWith(".new", StringComparison.Ordinal));
}
