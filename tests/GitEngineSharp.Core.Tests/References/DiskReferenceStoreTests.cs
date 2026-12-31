using System.Text;
using GitEngineSharp.References;
using GitEngineSharp.Repositories;

namespace GitEngineSharp.Core.Tests.References;

public sealed class DiskReferenceStoreTests : IDisposable
{
    private readonly ReferenceSample _sample = new();

    private DiskReferenceStore Store => _sample.Store;

    private ObjectId A => _sample.Ids[0];

    private ObjectId B => _sample.Ids[1];

    private ObjectId C => _sample.Ids[2];

    [Theory]
    [InlineData(GitHashAlgorithm.Sha1)]
    [InlineData(GitHashAlgorithm.Sha256)]
    public void References_written_by_Git_are_read(GitHashAlgorithm algorithm)
    {
        using var sample = new ReferenceSample(algorithm);
        var git = sample.Git;
        git.Git("branch", "a/b/packed", "HEAD~1");
        git.Git("tag", "-a", "-m", "t", "annotated");
        git.Git("tag", "both", "HEAD~2");
        git.Git("update-ref", "refs/stash", "HEAD");
        git.Git("pack-refs", "--all");
        git.Git("tag", "-f", "both", "HEAD");
        git.Git("branch", "a-loose");
        git.Git("branch", "é");
        git.Git("symbolic-ref", "refs/remotes/origin/HEAD", "refs/heads/a/b/packed");
        git.Git("update-ref", "ORIG_HEAD", "HEAD~1");

        var store = sample.Store;
        Check("");
        Check("refs/heads/");
        Check("refs/heads/a");
        Check("refs/heads/a/b/packed");
        Check("refs/none");
        Assert.Equal("refs/heads/main", store.Find("HEAD")!.SymbolicTarget.ToString());
        Assert.Equal(sample.Ids[2], store.Find("HEAD")!.TargetId);
        Assert.Equal("refs/heads/a/b/packed", store.Find("refs/remotes/origin/HEAD")!.SymbolicTarget.ToString());
        Assert.Equal(sample.Ids[1], store.Find("ORIG_HEAD")!.TargetId);
        foreach (var name in new[] { "refs/heads/none", "refs/heads", "refs/heads/a", "refs/heads/main/x", "FETCH_HEAD", "main", "../HEAD", "refs/../HEAD", "config", "CONFIG", "" })
        {
            Assert.Null(store.Find(name));
        }

        void Check(string prefix)
        {
            var expected = git.Git("for-each-ref", "--format=%(refname) %(objectname)").Split('\n')
                .Prepend($"HEAD {sample.Ids[2]}")
                .Where(l => l.StartsWith(prefix, StringComparison.Ordinal));
            var actual = store.List(prefix);
            Assert.Equal(expected, actual.Select(r => $"{r.Name} {r.TargetId}"));
            Assert.All(actual, r => Assert.Equal(r.TargetId, store.Find(r.Name)!.TargetId));
        }
    }

    [Fact]
    public void Head_can_be_detached_or_designate_a_missing_branch()
    {
        _sample.Git.Git("checkout", "-q", "--detach", "HEAD~1");
        Assert.Equal(B, Store.Find("HEAD")!.TargetId);
        Assert.Null(Store.Find("HEAD")!.SymbolicTarget);

        _sample.Git.Git("symbolic-ref", "HEAD", "refs/heads/new");
        Assert.Null(Store.Find("HEAD")!.TargetId);
        Assert.Null(Store.List("HEAD").Single().TargetId);
        Assert.Equal("refs/heads/new", Store.Find("HEAD")!.SymbolicTarget.ToString());
    }

    [Fact]
    public void Symbolic_links_are_read_as_symbolic_references()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        File.CreateSymbolicLink(Path.Join(_sample.GitDirectory, "refs", "heads", "link"), "refs/heads/main");
        Directory.CreateSymbolicLink(Path.Join(_sample.GitDirectory, "refs", "heads", "loop"), ".");
        Assert.Equal("refs/heads/main", _sample.Git.Git("symbolic-ref", "refs/heads/link"));
        Assert.Equal("refs/heads/main", Store.Find("refs/heads/link")!.SymbolicTarget.ToString());
        Assert.Equal(C, Store.Find("refs/heads/link")!.TargetId);
        Assert.ThrowsAny<Exception>(() => Store.List("refs/heads/"));
        File.Delete(Path.Join(_sample.GitDirectory, "refs", "heads", "loop"));

        // Several repositories can share a directory of references.
        var other = Path.Join(_sample.Git.Root, "shared");
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Join(other, "x"), $"{A}\n");
        Directory.CreateSymbolicLink(Path.Join(_sample.GitDirectory, "refs", "heads", "shared"), other);
        // Unlike this library, "git for-each-ref" leaves out the links that are symbolic references.
        Assert.Equal(
            _sample.Git.Git("for-each-ref", "--format=%(refname)").Split('\n').Prepend("refs/heads/link"),
            Store.List("refs/").Select(r => r.Name.ToString()));

        // The link of a reference is replaced, not its target.
        Update("refs/heads/link", A, followsSymbolic: false);
        Assert.Null(new FileInfo(Path.Join(_sample.GitDirectory, "refs", "heads", "link")).LinkTarget);
        Assert.Equal(C, Store.Find("refs/heads/main")!.TargetId);

        // The directory is that of the user, not one that became empty.
        Store.Update([new ReferenceUpdate("refs/heads/shared/x", null)], TestContext.Current.CancellationToken);
        Assert.True(Directory.Exists(other));
        Assert.True(Directory.Exists(Path.Join(_sample.GitDirectory, "refs", "heads", "shared")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("0123\n")]
    [InlineData("{0}x\n")]
    [InlineData("ref: \n")]
    [InlineData("ref: ../../config\n")]
    [InlineData("ref: refs/heads/a b\n")]
    [InlineData("ref: refs/heads/broken\n")]
    public void Broken_reference_is_an_error(string content)
    {
        _sample.Write("refs/heads/broken", string.Format(null, content, A));
        Assert.Throws<GitInvalidDataException>(() => Store.Find("refs/heads/broken"));
        Assert.Throws<GitInvalidDataException>(() => Store.List(default));
        Assert.Single(Store.List("refs/heads/main"));
        var state = _sample.GetState();
        Assert.ThrowsAny<GitException>(() => Update("refs/heads/broken", A));
        Assert.Equal(state, _sample.GetState());
    }

    [Theory]
    [InlineData("{0}", true)]
    [InlineData("{0}  comment\n", true)]
    [InlineData("ref:refs/heads/main", true)]
    [InlineData("ref: \t refs/heads/main \r\n", true)]
    public void Unusual_files_are_read_like_Git(string content, bool isValid)
    {
        _sample.Write("refs/heads/x", string.Format(null, content, C));
        Assert.Equal(isValid, _sample.Git.TryRun("rev-parse", "--verify", "-q", "refs/heads/x").ExitCode == 0);
        Assert.Equal(C, Store.Find("refs/heads/x")!.TargetId);
    }

    [Fact]
    public void Files_that_are_not_references_are_not_ignored_silently()
    {
        _sample.Write("refs/heads/.hidden", "x");
        _sample.Write("refs/heads/x.lock", "x");
        Assert.Equal(2, Store.List(default).Count);
        _sample.Write("refs/heads/a@{b", $"{A}\n");
        Assert.Throws<GitInvalidDataException>(() => Store.List(default));
        Assert.Null(Store.Find("refs/heads/a@{b"));
    }

    [Fact]
    public async Task Pipe_does_not_block()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using (var process = System.Diagnostics.Process.Start("mkfifo", Path.Join(_sample.GitDirectory, "refs", "heads", "pipe")))
        {
            await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        }

        await Task.Run(() => Assert.Throws<GitInvalidDataException>(() => Store.Find("refs/heads/pipe")), TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    [Fact]
    public void Worktrees_have_their_own_references()
    {
        var git = _sample.Git;
        git.Git("worktree", "add", "-q", "-b", "side", "../other", "HEAD~1");
        var other = Path.Join(git.Root, "other");
        var store = _sample.Open(other);
        git.Git("update-ref", "refs/bisect/bad", A.ToString());
        store.Update(
            [
                new ReferenceUpdate("refs/bisect/good", ReferenceValue.To(B)),
                new ReferenceUpdate("refs/worktree/x", ReferenceValue.To(B)),
                new ReferenceUpdate("refs/heads/shared", ReferenceValue.To(B)),
                new ReferenceUpdate("ORIG_HEAD", ReferenceValue.To(C)),
                new ReferenceUpdate("main-worktree/refs/bisect/from-other", ReferenceValue.To(C)),
            ],
            TestContext.Current.CancellationToken);

        Assert.Equal(git.Git("for-each-ref", "--format=%(refname)"), string.Join('\n', Store.List("refs/").Select(r => r.Name)));
        Assert.Equal(git.Git("-C", other, "for-each-ref", "--format=%(refname)"), string.Join('\n', store.List("refs/").Select(r => r.Name)));
        Assert.Equal("refs/heads/side", store.Find("HEAD")!.SymbolicTarget.ToString());
        Assert.Null(Store.Find("ORIG_HEAD"));
        foreach (var name in new[] { "worktrees/other/HEAD", "worktrees/other/refs/bisect/good", "worktrees/other/ORIG_HEAD", "main-worktree/HEAD", "main-worktree/refs/bisect/bad" })
        {
            foreach (var (path, reader) in new[] { (git.Path, Store), (other, store) })
            {
                Assert.Equal(git.Git("-C", path, "rev-parse", name), reader.Find(name)!.TargetId.ToString());
            }
        }

        Assert.Null(Store.Find("worktrees/other/refs/heads/main"));
        Assert.Null(Store.Find("worktrees/other/config"));
        Assert.Null(Store.Find("main-worktree/refs/heads/main"));

        // Only the log of the worktree on this branch mentions its moves.
        store.Update([new ReferenceUpdate("HEAD", ReferenceValue.To(C)) { Message = "moved" }], TestContext.Current.CancellationToken);
        Assert.Equal(C, Store.Find("refs/heads/side")!.TargetId);
        Assert.StartsWith($"{C.ToString()[..7]} HEAD@{{0}}: moved\n", git.Git("-C", other, "reflog", "--abbrev=7"), StringComparison.Ordinal);
        Assert.DoesNotContain("moved", git.Git("reflog"), StringComparison.Ordinal);
        Assert.Equal("moved", Store.ReadLog("refs/heads/side").First().Message);
        Assert.Equal("moved", Store.ReadLog("worktrees/other/HEAD").First().Message);
    }

    [Fact]
    public void Reftable_is_refused()
    {
        _sample.Git.Git("config", "core.repositoryFormatVersion", "1");
        _sample.Git.Git("config", "extensions.refStorage", "reftable");
        var error = Assert.Throws<GitFeatureNotSupportedException>(() => _sample.Open());
        Assert.Equal(GitFeature.RepositoryFormat, error.Feature);
    }

    [Fact]
    public void Configuration_can_depend_on_the_branch()
    {
        File.WriteAllText(Path.Join(_sample.Git.Root, "included"), "[a]\n b = c\n");
        _sample.Git.Git("config", "includeIf.onbranch:topic/.path", "../../included");
        _sample.Git.Git("checkout", "-q", "-b", "topic/x");
        Assert.Equal("c", _sample.Git.Git("config", "a.b"));
        Assert.Equal("c", Open().Configuration.GetString("a.b"));
        _sample.Git.Git("checkout", "-q", "--detach");
        Assert.Null(Open().Configuration.GetString("a.b"));

        DiskRepository Open() => DiskRepository.Open(
            _sample.Git.Path,
            new GitRepositoryOptions(),
            RepositoryEnvironment.Read(n => n == "GIT_CONFIG_NOSYSTEM" ? "1" : null) with { IsOwned = _ => true });
    }

    [Theory]
    [InlineData("a", true)]
    [InlineData("a.b", true)]
    [InlineData("con1", true)]
    [InlineData("com", true)]
    [InlineData("a.", false)]
    [InlineData("a|b", false)]
    [InlineData("con", false)]
    [InlineData("Aux.txt", false)]
    [InlineData("COM1", false)]
    [InlineData("lpt9.x", false)]
    public void Names_reserved_by_Windows_are_known(string name, bool isPossible) =>
        Assert.Equal(isPossible, ReferenceFile.IsPossibleOnWindows(name));

    [Fact]
    public void Names_that_are_not_UTF8_are_an_error()
    {
        var name = new GitPath((byte[])[.. "refs/heads/"u8, 0xFF]);
        Assert.Throws<GitException>(() => Store.Find(name));
        Assert.Throws<GitException>(() => Store.Update([new ReferenceUpdate(name, ReferenceValue.To(A))], TestContext.Current.CancellationToken));
        if (OperatingSystem.IsLinux())
        {
            RunGit("create", $" {A}\n");
            Assert.Throws<GitInvalidDataException>(() => Store.List(default));

            // Once packed, it can be read.
            _sample.Git.Git("pack-refs", "--all");
            Assert.Contains(name, Store.List(default).Select(r => r.Name));
            RunGit("delete", "\n");
        }

        void RunGit(string command, string end) =>
            _sample.Git.GitWithInput((byte[])[.. Encoding.ASCII.GetBytes(command + " "), .. name.Bytes, .. Encoding.ASCII.GetBytes(end)], "update-ref", "--stdin");
    }

    public void Dispose() => _sample.Dispose();

    private void Update(string name, ObjectId id, bool followsSymbolic = true) => Store.Update(
        [new ReferenceUpdate(name, ReferenceValue.To(id)) { FollowsSymbolic = followsSymbolic }], TestContext.Current.CancellationToken);
}
