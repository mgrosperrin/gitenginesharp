using System.Globalization;
using System.Text;
using GitEngineSharp.Client.Tests.Http;
using GitEngineSharp.Tests;
using Microsoft.AspNetCore.Http;

namespace GitEngineSharp.Client.Tests;

public class GitRemoteFetchTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public static TheoryData<int, GitHashAlgorithm> Servers => new()
    {
        { 0, GitHashAlgorithm.Sha1 }, { 0, GitHashAlgorithm.Sha256 }, { 2, GitHashAlgorithm.Sha1 }, { 2, GitHashAlgorithm.Sha256 },
    };

    [Theory]
    [MemberData(nameof(Servers))]
    public async Task Clone_is_the_same_as_that_of_Git(int version, GitHashAlgorithm algorithm)
    {
        await using var server = await Server.StartAsync(version, algorithm);
        using var clone = await server.Remote.CloneAsync(cancellationToken: Cancellation);

        Assert.Equal(algorithm, clone.HashAlgorithm);
        Assert.False(clone.IsShallow);
        server.AssertSameAsGitClone(clone);

        // Everything is there, and can be read by several threads.
        var objects = server.Repository.Git("rev-list", "--objects", "--all", "--no-object-names").Split('\n');
        var types = server.Repository.GitWithInput(Encoding.ASCII.GetBytes(string.Join('\n', objects)), "cat-file", "--batch-check").Split('\n');
        Parallel.ForEach(types, line =>
        {
            var id = ObjectId.Parse(line.Split(' ')[0]);
            Assert.True(clone.Contains(id));
            GitObject? value = line.Split(' ')[1] switch
            {
                "commit" => clone.ReadCommit(id),
                "tree" => clone.ReadTree(id),
                "blob" => clone.ReadBlob(id),
                _ => null,
            };
            Assert.True(value is null || value.Id == id);
        });

        var commit = clone.ReadCommit(clone.Head.TargetId!.Value, Cancellation);
        var file = Assert.Single(clone.ReadTree(commit.TreeId, Cancellation).Entries, e => e.Name == "file");
        Assert.Equal(server.Repository.Run([], "show", "main:file"), clone.ReadBlob(file.Id, Cancellation).Content.ToArray());
    }

    [Theory]
    [MemberData(nameof(Servers))]
    public async Task Fetch_only_receives_what_is_missing(int version, GitHashAlgorithm algorithm)
    {
        await using var server = await Server.StartAsync(version, algorithm);
        using var clone = await server.Remote.CloneAsync(cancellationToken: Cancellation);
        var before = clone.FindReference("refs/remotes/origin/main")!.TargetId!.Value;
        Assert.Equal(0, (await server.Remote.FetchAsync(clone, cancellationToken: Cancellation)).ReceivedObjectCount);

        server.Commit("main", 2);
        server.Repository.Git("tag", "light", "main~1");
        server.Repository.Git("tag", "-a", "-m", "m", "annotated", "main");
        server.Repository.Git("tag", "elsewhere", server.Repository.Git("commit-tree", "-m", "x", "main^{tree}"));
        var result = await server.Remote.FetchAsync(clone, cancellationToken: Cancellation);

        var after = server.Resolve("main");
        Assert.Equal(server.Count("main", "annotated", $"^{before}"), result.ReceivedObjectCount);
        Assert.Equal(
            [
                ("refs/remotes/origin/main", before, after, GitReferenceUpdateStatus.Updated),
                ("refs/tags/annotated", null, server.Resolve("annotated"), GitReferenceUpdateStatus.Created),
                ("refs/tags/light", null, server.Resolve("light"), GitReferenceUpdateStatus.Created),
            ],
            result.Updates.Select(u => (u.Name.ToString(), u.OldId, u.NewId!.Value, u.Status)));

        // The local branch belongs to the application.
        Assert.Equal(before, clone.FindReference("refs/heads/main")!.TargetId);

        // All the tags, including those that belong to no branch.
        result = await server.Remote.FetchAsync(clone, new GitFetchOptions { Tags = GitTagFetchMode.All }, Cancellation);
        Assert.Equal("refs/tags/elsewhere", Assert.Single(result.Updates).Name.ToString());
        Assert.Equal(1, result.ReceivedObjectCount);
    }

    [Theory]
    [MemberData(nameof(Servers))]
    public async Task Rewritten_branch_only_costs_its_new_commits(int version, GitHashAlgorithm algorithm)
    {
        await using var server = await Server.StartAsync(version, algorithm);
        server.Commit("main", 40);
        using var clone = await server.Remote.CloneAsync(new GitFetchOptions { Branches = ["main"], Tags = GitTagFetchMode.None }, Cancellation);

        // None of the commits that both sides have is the tip of a branch any more.
        server.Repository.Git("branch", "-D", "other");
        server.Repository.Git("tag", "-d", "v1");
        server.Repository.Git("reset", "-q", "--hard", "main~30");
        var common = server.Resolve("main");
        server.Commit("main", 1);
        var result = await server.Remote.FetchAsync(clone, cancellationToken: Cancellation);

        Assert.Equal(server.Count("main", $"^{common}"), result.ReceivedObjectCount);
        Assert.Equal(GitReferenceUpdateStatus.Updated, Assert.Single(result.Updates).Status);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task Old_common_tag_does_not_make_the_server_send_more(int version)
    {
        await using var server = await Server.StartAsync(version);
        server.Commit("main", 60, randomLength: 10_000);
        server.Repository.Git("tag", "old", "main~58");
        using var clone = await server.Remote.CloneAsync(cancellationToken: Cancellation);

        // The commits that are lost are more numerous than those of the first request.
        server.Repository.Git("reset", "-q", "--hard", "main~30");
        server.Commit("main", 1, randomLength: 10_000);
        var before = server.SentLength;
        var result = await server.Remote.FetchAsync(clone, cancellationToken: Cancellation);

        // The commit, two directories and two files.
        Assert.Equal(5, result.ReceivedObjectCount);
        Assert.InRange(server.SentLength - before, 10_000, 30_000);
    }

    [Fact]
    public async Task Failure_of_the_tags_cancels_everything()
    {
        await using var server = await Server.StartAsync(version: 0);
        using var clone = await server.Remote.CloneAsync(new GitFetchOptions { Branches = ["other"], Tags = GitTagFetchMode.None }, Cancellation);
        server.Commit("main", 1);
        server.Repository.Git("tag", "-a", "-m", "m", "v2", "main~1");
        var (before, main) = (clone.GetReferences().Select(r => r.ToString()), server.Resolve("main"));

        // The server only fails for the second request, that of the tags.
        server.MaxUploadCount = 1;
        await Assert.ThrowsAsync<GitHttpException>(
            () => server.Remote.FetchAsync(clone, new GitFetchOptions { Branches = ["main"], Depth = 2 }, Cancellation));

        Assert.False(clone.IsShallow);
        Assert.False(clone.Contains(main));
        Assert.Equal(before, clone.GetReferences().Select(r => r.ToString()));
        server.MaxUploadCount = int.MaxValue;
        await server.Remote.FetchAsync(clone, cancellationToken: Cancellation);
        Assert.False(clone.IsShallow);
        Assert.NotNull(clone.FindReference("refs/tags/v2"));
    }

    [Theory]
    [MemberData(nameof(Servers))]
    public async Task Depth_is_respected_then_changed(int version, GitHashAlgorithm algorithm)
    {
        await using var server = await Server.StartAsync(version, algorithm);
        using var clone = await server.Remote.CloneAsync(new GitFetchOptions { Branches = ["main"], Depth = 1 }, Cancellation);

        Assert.True(clone.IsShallow);
        Assert.Equal([server.Resolve("main")], clone.ShallowCommitIds);
        Assert.False(clone.Contains(server.Resolve("main~1")));
        Assert.Empty(clone.GetReferences("refs/tags/"));

        // Without a depth, the limits stay where they are.
        server.Commit("main", 2);
        await server.Remote.FetchAsync(clone, new GitFetchOptions { Branches = ["main"] }, Cancellation);
        Assert.Equal([server.Resolve("main~2")], clone.ShallowCommitIds);
        Assert.True(clone.Contains(server.Resolve("main~2")));
        Assert.False(clone.Contains(server.Resolve("main~3")));

        await server.Remote.FetchAsync(clone, new GitFetchOptions { Branches = ["main"], Depth = 4 }, Cancellation);
        Assert.Equal([server.Resolve("main~3")], clone.ShallowCommitIds);

        await server.Remote.FetchAsync(clone, new GitFetchOptions { Depth = GitFetchOptions.UnlimitedDepth }, Cancellation);
        Assert.False(clone.IsShallow);
        Assert.True(clone.Contains(server.Resolve("main~6")));
        Assert.NotNull(clone.FindReference("refs/tags/v1"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task Truncated_history_of_the_server_is_never_hidden(int version)
    {
        await using var server = await Server.StartAsync(version);
        using var complete = await server.Remote.CloneAsync(new GitFetchOptions { Branches = ["other"] }, Cancellation);
        server.Repository.Git("tag", "-d", "v1");
        File.WriteAllText(Path.Combine(server.Repository.Path, ".git", "shallow"), $"{server.Resolve("main~1")}\n");

        using var clone = await server.Remote.CloneAsync(new GitFetchOptions { Branches = ["main"] }, Cancellation);
        Assert.Equal([server.Resolve("main~1")], clone.ShallowCommitIds);

        // A complete repository does not become truncated without an explicit request.
        await Assert.ThrowsAsync<GitException>(
            () => server.Remote.FetchAsync(complete, new GitFetchOptions { Branches = ["main"] }, Cancellation));
        Assert.False(complete.IsShallow);
        Assert.Null(complete.FindReference("refs/remotes/origin/main"));
        await server.Remote.FetchAsync(complete, new GitFetchOptions { Branches = ["main"], Depth = 1 }, Cancellation);
        Assert.Equal([server.Resolve("main")], complete.ShallowCommitIds);
    }

    [Fact]
    public async Task Branches_and_tags_can_be_chosen()
    {
        await using var server = await Server.StartAsync();
        using var clone = await server.Remote.CloneAsync(
            new GitFetchOptions { Branches = ["other"], Tags = GitTagFetchMode.None, RemoteName = "server" }, Cancellation);

        Assert.Equal(["HEAD", "refs/heads/other", "refs/remotes/server/other"], clone.GetReferences().Select(r => r.Name.ToString()));
        Assert.Equal("refs/heads/other", clone.Head.SymbolicTarget.ToString());
        Assert.False(clone.Contains(server.Resolve("main")));

        var error = await Assert.ThrowsAsync<GitException>(
            () => server.Remote.FetchAsync(clone, new GitFetchOptions { Branches = ["main", "missing"] }, Cancellation));
        Assert.Contains("'missing' does not exist", error.Message, StringComparison.Ordinal);
        Assert.False(clone.Contains(server.Resolve("main")));
    }

    [Fact]
    public async Task Conflicts_are_reported_and_old_branches_forgotten_on_request()
    {
        await using var server = await Server.StartAsync();
        using var clone = await server.Remote.CloneAsync(cancellationToken: Cancellation);
        var tag = server.Resolve("v1");
        server.Repository.Git("tag", "-f", "v1", "main");
        server.Repository.Git("branch", "-m", "other", "other/name");

        var result = await server.Remote.FetchAsync(clone, new GitFetchOptions { Tags = GitTagFetchMode.All }, Cancellation);
        Assert.Equal(["refs/remotes/origin/other/name", "refs/tags/v1"], result.Updates.Select(u => u.Name.ToString()));
        Assert.All(result.Updates, u => Assert.True(u is { Status: GitReferenceUpdateStatus.Rejected, Reason: not null }));
        Assert.Equal(tag, clone.FindReference("refs/tags/v1")!.TargetId);

        result = await server.Remote.FetchAsync(clone, new GitFetchOptions { Prune = true }, Cancellation);
        Assert.Equal(
            [("refs/remotes/origin/other", GitReferenceUpdateStatus.Deleted), ("refs/remotes/origin/other/name", GitReferenceUpdateStatus.Created)],
            result.Updates.Select(u => (u.Name.ToString(), u.Status)));
        Assert.NotNull(clone.FindReference("refs/remotes/origin/HEAD"));
    }

    [Theory]
    [MemberData(nameof(Servers))]
    public async Task Empty_or_detached_servers_can_be_cloned(int version, GitHashAlgorithm algorithm)
    {
        await using var server = await Server.StartAsync(version, algorithm, commits: 0);
        using (var clone = await server.Remote.CloneAsync(cancellationToken: Cancellation))
        {
            Assert.Equal(algorithm, clone.HashAlgorithm);
            var head = Assert.Single(clone.GetReferences());
            Assert.Equal(("HEAD", "refs/heads/main", null), (head.Name.ToString(), head.SymbolicTarget.ToString(), head.TargetId));
        }

        server.Commit("main", 2);
        server.Repository.Git("checkout", "-q", "--detach");
        server.Commit("HEAD", 1);
        using (var clone = await server.Remote.CloneAsync(cancellationToken: Cancellation))
        {
            Assert.Equal((server.Resolve("HEAD"), null), (clone.Head.TargetId!.Value, clone.Head.SymbolicTarget));
            Assert.Equal(server.Resolve("main"), clone.ReadCommit(server.Resolve("HEAD"), Cancellation).ParentIds[0]);
        }

        using var other = new GitRepository(algorithm == GitHashAlgorithm.Sha1 ? GitHashAlgorithm.Sha256 : GitHashAlgorithm.Sha1);
        await Assert.ThrowsAsync<GitException>(() => server.Remote.FetchAsync(other, cancellationToken: Cancellation));
        Assert.Empty(other.GetReferences());
    }

    [Fact]
    public async Task Incomplete_or_inconsistent_packs_change_nothing()
    {
        using var origin = new TestRepository();
        File.WriteAllText(Path.Combine(origin.Path, "file"), "content");
        origin.Git("add", ".");
        origin.Git("commit", "-q", "-m", "m");
        var (commit, tree, blob) = (origin.Git("rev-parse", "HEAD"), origin.Git("rev-parse", "HEAD^{tree}"), origin.Git("rev-parse", "HEAD:file"));
        using var repository = new GitRepository(GitHashAlgorithm.Sha1);
        foreach (var (tip, objects, expected) in new[]
        {
            (commit, new[] { commit, tree }, blob),
            (commit, [commit, blob], tree),
            (commit, [tree, blob], commit),
            (tree, [tree, blob], "of type Tree, not Commit"),
            (blob, [blob], "of type Blob, not Commit"),
            (commit, [commit, tree, blob], null),
            (tree, [tree], "does not designate a commit"),
        })
        {
            var pack = origin.Run(Encoding.ASCII.GetBytes(string.Join('\n', objects)), "pack-objects", "--stdout", "-q");
            await using var server = await StartFakeServerAsync(tip, pack);
            using var client = TestServer.CreateClient();
            using var remote = new GitRemote(new Uri(server.Uri, "repo").ToString(), httpOptions: new GitHttpOptions { HttpClient = client });
            if (expected is null)
            {
                Assert.Equal(3, (await remote.FetchAsync(repository, cancellationToken: Cancellation)).ReceivedObjectCount);
                continue;
            }

            var error = await Assert.ThrowsAsync<GitInvalidDataException>(() => remote.FetchAsync(repository, cancellationToken: Cancellation));
            Assert.Contains(expected, error.Message, StringComparison.Ordinal);
            var isKnown = repository.Contains(ObjectId.Parse(commit));
            Assert.Equal(isKnown ? [commit] : [], repository.GetReferences().Select(r => r.TargetId.ToString()));
            Assert.Equal(isKnown, repository.Contains(ObjectId.Parse(tree)));
        }
    }

    [Fact]
    public async Task Pack_that_is_too_large_is_refused()
    {
        await using var server = await Server.StartAsync();

        var error = await Assert.ThrowsAsync<GitInvalidDataException>(
            () => server.Remote.CloneAsync(new GitFetchOptions { MaxPackLength = 1000 }, Cancellation));

        Assert.Contains("limit of 1000 bytes", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Invalid_options_are_refused()
    {
        using var remote = new GitRemote("https://localhost:1/repo");
        foreach (var options in new GitFetchOptions[]
        {
            new() { Depth = 0 }, new() { Branches = [] }, new() { Branches = ["a..b"] }, new() { RemoteName = "../x" },
            new() { MaxPackLength = 0 }, new() { Tags = (GitTagFetchMode)9 },
        })
        {
            await Assert.ThrowsAsync<ArgumentException>(() => remote.CloneAsync(options, Cancellation));
        }
    }

    [Fact]
    public async Task Missing_objects_and_wrong_types_are_errors()
    {
        await using var server = await Server.StartAsync();
        using var clone = await server.Remote.CloneAsync(cancellationToken: Cancellation);
        var (commit, missing) = (clone.Head.TargetId!.Value, ObjectId.Parse(new string('1', 40)));

        Assert.Equal(missing, Assert.Throws<GitObjectNotFoundException>(() => clone.ReadBlob(missing, Cancellation)).ObjectId);
        Assert.Contains("Commit, not Tree", Assert.Throws<GitException>(() => clone.ReadTree(commit, Cancellation)).Message, StringComparison.Ordinal);
        Assert.Null(clone.FindReference("refs/heads/missing"));
    }

    private static Task<TestServer> StartFakeServerAsync(string tip, byte[] pack) => TestServer.StartAsync(async context =>
    {
        using var body = new MemoryStream();
        await context.Request.Body.CopyToAsync(body);
        var response = context.Response;
        if (context.Request.Method == "GET")
        {
            response.ContentType = "application/x-git-upload-pack-advertisement";
            await response.WriteAsync("000eversion 2\n000cls-refs\n000afetch\n0000");
            return;
        }

        response.ContentType = "application/x-git-upload-pack-result";
        if (Encoding.UTF8.GetString(body.ToArray()).Contains("command=ls-refs", StringComparison.Ordinal))
        {
            await response.WriteAsync(Packet($"{tip} refs/heads/main\n") + "0000");
            return;
        }

        await response.WriteAsync(Packet("packfile\n"));
        await response.WriteAsync((pack.Length + 5).ToString("x4", CultureInfo.InvariantCulture) + "\u0001");
        await response.Body.WriteAsync(pack);
        await response.WriteAsync("0000");

        static string Packet(string text) => (text.Length + 4).ToString("x4", CultureInfo.InvariantCulture) + text;
    });

    /// <summary>A repository with two branches, "main" and "other", and an annotated tag, behind an HTTPS server.</summary>
    private sealed class Server : IAsyncDisposable
    {
        private TestServer _server = null!;
        private HttpClient _client = null!;
        private int _count;
        private int _uploadCount;

        /// <summary>The size of all the answers.</summary>
        public long SentLength { get; private set; }

        /// <summary>How many packs or negotiations are accepted before the server fails.</summary>
        public int MaxUploadCount
        {
            get;
            set
            {
                (field, _uploadCount) = (value, 0);
            }
        } = int.MaxValue;

        public required TestRepository Repository { get; init; }

        public GitRemote Remote { get; private set; } = null!;

        public static async Task<Server> StartAsync(int version = 2, GitHashAlgorithm algorithm = GitHashAlgorithm.Sha1, int commits = 5)
        {
            var result = new Server { Repository = new TestRepository(algorithm) };
            var serve = GitHttpBackend.Serve(result.Repository);
            result._server = await TestServer.StartAsync(async context =>
            {
                if (context.Request.Method == "POST" && ++result._uploadCount > result.MaxUploadCount)
                {
                    context.Response.StatusCode = 500;
                    return;
                }

                if (version < 2)
                {
                    context.Request.Headers.Remove("Git-Protocol");
                }

                var output = context.Response.Body;
                using var response = new MemoryStream();
                context.Response.Body = response;
                await serve(context);
                context.Response.Body = output;
                result.SentLength += response.Length;
                await output.WriteAsync(response.ToArray());
            });
            result._client = TestServer.CreateClient();
            result.Remote = new GitRemote(
                new Uri(result._server.Uri, "repo").ToString(), httpOptions: new GitHttpOptions { HttpClient = result._client });
            if (commits > 0)
            {
                result.Commit("main", commits);
                result.Repository.Git("tag", "-a", "-m", "m", "v1", "main~3");
                result.Repository.Git("branch", "other", "main~2");
            }

            return result;
        }

        /// <summary>Adds commits to the current branch. Each one changes two of the four objects under the root.</summary>
        public void Commit(string branch, int count, int randomLength = 0)
        {
            Assert.Equal(branch, _count == 0 ? "main" : Repository.Git("rev-parse", "--abbrev-ref", "HEAD"));
            for (var i = 0; i < count; i++)
            {
                _count++;
                Directory.CreateDirectory(Path.Combine(Repository.Path, "directory"));
                File.AppendAllText(Path.Combine(Repository.Path, "file"), string.Concat(Enumerable.Range(0, 50).Select(l => $"line {_count} {l}\n")));
                var random = new byte[randomLength];
                new Random(_count).NextBytes(random);
                File.WriteAllText(Path.Combine(Repository.Path, "directory", $"{_count % 3}"), $"{_count}{Convert.ToBase64String(random)}");
                Repository.Environment["GIT_COMMITTER_DATE"] = $"{1700000000 + (_count * 100)} +0000";
                Repository.Git("add", ".");
                Repository.Git("commit", "-q", "-m", $"commit {_count}");
            }
        }

        public ObjectId Resolve(string revision) => ObjectId.Parse(Repository.Git("rev-parse", revision));

        public int Count(params string[] revisions) => Repository.Git(["rev-list", "--objects", .. revisions]).Split('\n').Length;

        public void AssertSameAsGitClone(GitRepository clone)
        {
            var path = Path.Combine(Repository.Root, "clone");
            Repository.Git("clone", "-q", "--no-checkout", $"file://{Repository.Path}", path);
            var expected = Repository.Git("-C", path, "for-each-ref", "--format=%(refname) %(objectname) %(symref)").Split('\n').Select(l => l.Trim());
            var actual = clone.GetReferences("refs/").Select(r => $"{r.Name} {r.TargetId} {r.SymbolicTarget}".Trim());
            Assert.Equal(expected, actual);
            Assert.Equal(Repository.Git("-C", path, "symbolic-ref", "HEAD"), clone.Head.SymbolicTarget.ToString());
        }

        public async ValueTask DisposeAsync()
        {
            Remote.Dispose();
            _client.Dispose();
            await _server.DisposeAsync();
            Repository.Dispose();
        }
    }
}
