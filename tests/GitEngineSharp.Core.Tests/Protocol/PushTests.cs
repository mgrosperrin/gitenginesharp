using GitEngineSharp.Objects;
using GitEngineSharp.Protocol;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.Protocol;

/// <summary>Pushes to the official "git receive-pack".</summary>
public class PushTests
{
    private static readonly GitIdentity Identity = new("A", "a@x", DateTimeOffset.UnixEpoch);

    [Theory]
    [InlineData(GitHashAlgorithm.Sha1)]
    [InlineData(GitHashAlgorithm.Sha256)]
    public async Task References_are_created_updated_and_deleted(GitHashAlgorithm algorithm)
    {
        using var repository = new TestRepository(algorithm);
        var none = ObjectId.Null(algorithm);
        var (first, firstObjects) = CreateCommit(algorithm, "1");
        var (second, secondObjects) = CreateCommit(algorithm, "2", first.Id);

        Assert.All((await PushAsync(repository, [new("refs/heads/a", none, first.Id)], firstObjects)).Commands, c => Assert.Null(c.Error));

        // The parent of the second commit is only on the server.
        var report = await PushAsync(
            repository, [new("refs/heads/a", first.Id, second.Id), new("refs/heads/b", none, first.Id)], secondObjects);
        Assert.Null(report.UnpackError);
        Assert.Equal(["refs/heads/a", "refs/heads/b"], report.Commands.Select(c => c.Name.ToString()));
        Assert.All(report.Commands, c => Assert.Null(c.Error));
        Assert.Equal(second.Id.ToString(), repository.Git("rev-parse", "a"));
        Assert.Equal(first.Id.ToString(), repository.Git("rev-parse", "b"));
        repository.Git("fsck", "--strict", "--full");

        // Existing objects: the pack is empty. Deletion only: there is no pack.
        Assert.Null(Assert.Single((await PushAsync(repository, [new("refs/tags/t", none, first.Id)], [])).Commands).Error);
        Assert.Null(Assert.Single((await PushAsync(repository, [new("refs/heads/b", first.Id, none)], [])).Commands).Error);
        Assert.Equal("refs/heads/a\nrefs/tags/t", repository.Git("for-each-ref", "--format=%(refname)"));
    }

    [Fact]
    public async Task Nothing_changes_if_one_reference_has_moved()
    {
        using var repository = new TestRepository();
        var (first, firstObjects) = CreateCommit(GitHashAlgorithm.Sha1, "1");
        var (second, secondObjects) = CreateCommit(GitHashAlgorithm.Sha1, "2", first.Id);
        await PushAsync(repository, [new("refs/heads/a", default, first.Id), new("refs/heads/b", default, first.Id)], firstObjects);

        var report = await PushAsync(
            repository, [new("refs/heads/a", first.Id, second.Id), new("refs/heads/b", second.Id, first.Id)], secondObjects);

        Assert.All(report.Commands, c => Assert.NotNull(c.Error));
        Assert.Equal(first.Id.ToString(), repository.Git("rev-parse", "a"));
        Assert.Equal(first.Id.ToString(), repository.Git("rev-parse", "b"));
    }

    [Fact]
    public async Task Refusal_gives_its_reason_and_the_messages_of_the_server()
    {
        using var repository = new TestRepository();
        repository.Git("config", "receive.denyDeletes", "true");
        var (commit, objects) = CreateCommit(GitHashAlgorithm.Sha1, "1");
        await PushAsync(repository, [new("refs/heads/a", default, commit.Id)], objects);
        var messages = new ServerMessages();

        var report = await PushAsync(repository, [new("refs/heads/a", commit.Id, default)], [], messages);

        Assert.Equal("deletion prohibited", Assert.Single(report.Commands).Error);
        Assert.Equal("error: denying ref deletion for refs/heads/a", Assert.Single(messages.GetLines()));
    }

    [Fact]
    public async Task Missing_objects_are_refused_by_the_server()
    {
        using var repository = new TestRepository();
        var (commit, _) = CreateCommit(GitHashAlgorithm.Sha1, "1");

        var report = await PushAsync(repository, [new("refs/heads/a", default, commit.Id)], [ObjectSource.FromObject(commit)]);

        Assert.NotNull(Assert.Single(report.Commands).Error);
        Assert.Empty(repository.Git("for-each-ref"));
    }

    private static async Task<PushReport> PushAsync(
        TestRepository repository, PushCommand[] commands, ObjectSource[] objects, ServerMessages? messages = null)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = await new GitProcessTransport(repository).ConnectAsync(GitService.ReceivePack, cancellationToken);
        var server = await ReferenceAdvertisement.ReadAsync(new PacketReader(connection.Advertisement), cancellationToken);
        var request = PushRequest.Create(server, commands, objects);
        var response = await connection.ExchangeAsync(request.WriteAsync, cancellationToken);
        return await PushReport.ReadAsync(response, request, messages ?? new ServerMessages(), cancellationToken);
    }

    private static (GitCommit Commit, ObjectSource[] Objects) CreateCommit(GitHashAlgorithm algorithm, string content, params ObjectId[] parents)
    {
        var builder = new GitBlobTree(algorithm, content);
        var commit = GitCommit.Create(builder.Tree.Id, parents, Identity, Identity, content);
        return (commit, [ObjectSource.FromObject(commit), ObjectSource.FromObject(builder.Tree), ObjectSource.FromObject(builder.Blob)]);
    }

    private sealed class GitBlobTree(GitHashAlgorithm algorithm, string content)
    {
        public GitBlob Blob { get; } = GitBlob.Create(System.Text.Encoding.UTF8.GetBytes(content), algorithm);

        public GitTree Tree => field ??= GitTree.Create([new("file", GitFileMode.File, Blob.Id)], algorithm);
    }
}
