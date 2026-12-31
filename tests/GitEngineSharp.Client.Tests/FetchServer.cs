using GitEngineSharp.Client.Tests.Http;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Client.Tests;

/// <summary>A repository with two branches, "main" and "other", and an annotated tag, behind an HTTPS server.</summary>
internal sealed class FetchServer : IAsyncDisposable
{
    private TestServer _server = null!;
    private HttpClient _client = null!;
    private int _count;
    private int _uploadCount;

    /// <summary>The size of all the answers.</summary>
    public long SentLength { get; private set; }

    /// <summary>What to do before each pack or negotiation, or null.</summary>
    public Action? BeforeUpload { get; set; }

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

    /// <summary>The URL of the repository.</summary>
    public string Url { get; private set; } = null!;

    /// <summary>How to reach the server, whose certificate is only valid for the tests.</summary>
    public GitHttpOptions HttpOptions => new() { HttpClient = _client };

    public static async Task<FetchServer> StartAsync(int version = 2, GitHashAlgorithm algorithm = GitHashAlgorithm.Sha1, int commits = 5)
    {
        var result = new FetchServer { Repository = new TestRepository(algorithm) };
        var serve = GitHttpBackend.Serve(result.Repository);
        result._server = await TestServer.StartAsync(async context =>
        {
            if (context.Request.Method == "POST" && ++result._uploadCount > result.MaxUploadCount)
            {
                context.Response.StatusCode = 500;
                return;
            }

            if (context.Request.Method == "POST")
            {
                result.BeforeUpload?.Invoke();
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
        result.Url = new Uri(result._server.Uri, "repo").ToString();
        result.Remote = new GitRemote(result.Url, httpOptions: result.HttpOptions);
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
