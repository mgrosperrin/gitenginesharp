using System.Globalization;
using System.IO.Pipelines;
using System.Text;
using GitEngineSharp.Protocol;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.Protocol;

public class FetchTests
{
    private const string A = "0123456789abcdef0123456789abcdef01234567";
    private const string B = "89abcdef0123456789abcdef0123456789abcdef";
    private const string C = "ffffffff0123456789abcdef0123456789abcdef";

    private static readonly GitPath[] All = ["HEAD", "refs/"];

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public static TheoryData<int, GitHashAlgorithm> Servers => new()
    {
        { 0, GitHashAlgorithm.Sha1 }, { 0, GitHashAlgorithm.Sha256 }, { 1, GitHashAlgorithm.Sha1 },
        { 2, GitHashAlgorithm.Sha1 }, { 2, GitHashAlgorithm.Sha256 },
    };

    [Theory]
    [MemberData(nameof(Servers))]
    public async Task References_are_those_of_Git(int version, GitHashAlgorithm algorithm)
    {
        using var repository = CreateRepository(algorithm);
        var session = await OpenAsync(repository, version);

        var references = await session.ListReferencesAsync(All, Cancellation);

        Assert.Equal(algorithm, session.Algorithm);
        Assert.Equal(version == 2, session is FetchSessionV2);
        var expected = repository.Git("ls-remote", repository.Path).Split('\n').Order(StringComparer.Ordinal);
        Assert.Equal(expected, references.SelectMany(Format).Order(StringComparer.Ordinal));
        var head = Assert.Single(references, r => r.Name == "HEAD");
        Assert.Equal("refs/heads/main", head.SymbolicTarget!.Value.ToString());

        var tags = await session.ListReferencesAsync(["refs/tags/"], Cancellation);
        Assert.Equal("refs/tags/v1", Assert.Single(tags).Name.ToString());

        static IEnumerable<string> Format(RemoteReference reference) =>
            reference.PeeledId is { } peeled
                ? [$"{reference.Id}\t{reference.Name}", $"{peeled}\t{reference.Name}^{{}}"]
                : [$"{reference.Id}\t{reference.Name}"];
    }

    [Theory]
    [MemberData(nameof(Servers))]
    public async Task Empty_repository_has_no_references(int version, GitHashAlgorithm algorithm)
    {
        using var repository = new TestRepository(algorithm);
        var session = await OpenAsync(repository, version);

        var references = await session.ListReferencesAsync(All, Cancellation);

        Assert.Equal(algorithm, session.Algorithm);
        if (version == 2)
        {
            Assert.Equal(new RemoteReference("HEAD", null, "refs/heads/main"), Assert.Single(references));
        }
        else
        {
            Assert.Empty(references);
        }
    }

    [Theory]
    [MemberData(nameof(Servers))]
    public async Task Clone_receives_everything(int version, GitHashAlgorithm algorithm)
    {
        using var repository = CreateRepository(algorithm);
        using var copy = new TestRepository(algorithm);
        var session = await OpenAsync(repository, version);

        var response = await session.FetchAsync(
            new FetchRequest { Wants = [Resolve(repository, "main"), Resolve(repository, "v1")], IsDone = true }, Cancellation);

        await ReceiveAsync(copy, response);
        Assert.Empty(response.Shallow);
        Assert.Equal(repository.Git("rev-list", "--objects", "main", "v1"), copy.Git("rev-list", "--objects", $"{Resolve(repository, "main")}", $"{Resolve(repository, "v1")}"));
    }

    [Theory]
    [MemberData(nameof(Servers))]
    public async Task Negotiation_finds_what_is_common(int version, GitHashAlgorithm algorithm)
    {
        using var repository = CreateRepository(algorithm);
        using var copy = new TestRepository(algorithm);
        copy.Git("fetch", "-q", repository.Path, "v1");
        copy.Git("reset", "-q", "--hard", "FETCH_HEAD");
        copy.Git("commit", "-q", "--allow-empty", "-m", "unknown to the server");
        var (common, unknown) = (Resolve(repository, "main~3"), Resolve(copy, "HEAD"));
        var request = new FetchRequest { Wants = [Resolve(repository, "main")], Haves = [common, unknown] };
        var session = await OpenAsync(repository, version);

        var nothing = await session.FetchAsync(request with { Haves = [unknown] }, Cancellation);
        Assert.Empty(nothing.Common);
        Assert.False(nothing.IsReady);
        Assert.Null(nothing.Pack);

        var response = await session.FetchAsync(request, Cancellation);
        Assert.Equal([common], response.Common);
        Assert.True(response.IsReady);

        // With the v2, the pack comes as soon as the server is ready.
        Assert.Equal(version == 2, response.Pack is not null);
        response = response.Pack is null ? await session.FetchAsync(request with { IsDone = true }, Cancellation) : response;
        await ReceiveAsync(copy, response);
        copy.Git("fsck", "--full", "--strict");
        Assert.Equal("6", copy.Git("rev-list", "--count", $"{Resolve(repository, "main")}"));
    }

    [Theory]
    [MemberData(nameof(Servers))]
    public async Task History_can_be_truncated_then_extended(int version, GitHashAlgorithm algorithm)
    {
        using var repository = CreateRepository(algorithm);
        using var copy = new TestRepository(algorithm);
        var main = Resolve(repository, "main");
        var session = await OpenAsync(repository, version);
        Assert.True(session.CanLimitDepth);

        var response = await session.FetchAsync(new FetchRequest { Wants = [main], Depth = 2, IsDone = true }, Cancellation);
        Assert.Equal([Resolve(repository, "main~1")], response.Shallow);
        SetShallow(copy, response.Shallow);
        await ReceiveAsync(copy, response);
        Assert.Equal("2", copy.Git("rev-list", "--count", $"{main}"));

        response = await session.FetchAsync(
            new FetchRequest { Wants = [main], Haves = [main], Shallow = response.Shallow, Depth = 4, IsDone = true }, Cancellation);
        Assert.Equal([Resolve(repository, "main~3")], response.Shallow);
        Assert.Equal([Resolve(repository, "main~1")], response.Unshallow);
        SetShallow(copy, response.Shallow);
        await ReceiveAsync(copy, response);
        Assert.Equal("4", copy.Git("rev-list", "--count", $"{main}"));

        response = await session.FetchAsync(
            new FetchRequest { Wants = [main], Since = DateTimeOffset.FromUnixTimeSeconds(1700000301), IsDone = true }, Cancellation);
        Assert.Equal([Resolve(repository, "main~2")], response.Shallow);

        response = await session.FetchAsync(
            new FetchRequest { Wants = [main], Excluded = ["refs/tags/v1"], IsDone = true }, Cancellation);
        Assert.Equal([Resolve(repository, "main~2")], response.Shallow);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task Truncated_history_of_the_server_is_reported(int version)
    {
        using var origin = CreateRepository(GitHashAlgorithm.Sha1);
        using var repository = new TestRepository();
        repository.Git("fetch", "-q", "--depth=2", $"file://{origin.Path}", "main");
        repository.Git("reset", "-q", "--hard", "FETCH_HEAD");
        var session = await OpenAsync(repository, version);

        var response = await session.FetchAsync(new FetchRequest { Wants = [Resolve(repository, "main")], IsDone = true }, Cancellation);

        Assert.Equal([Resolve(origin, "main~1")], response.Shallow);

        session = await OpenAsync(repository, version);
        response = await session.FetchAsync(
            new FetchRequest { Wants = [Resolve(repository, "main")], Depth = 1, IsDone = true }, Cancellation);
        Assert.Equal([Resolve(origin, "main")], response.Shallow);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task Tags_come_with_their_commits_if_requested(int version)
    {
        using var repository = CreateRepository(GitHashAlgorithm.Sha1);
        foreach (var includesTags in new[] { false, true })
        {
            using var copy = new TestRepository();
            var session = await OpenAsync(repository, version);
            var response = await session.FetchAsync(
                new FetchRequest { Wants = [Resolve(repository, "main")], IncludesTags = includesTags, IsDone = true }, Cancellation);
            await ReceiveAsync(copy, response);

            var objects = copy.Git("cat-file", "--batch-all-objects", "--batch-check=%(objecttype)").Split('\n');
            Assert.Equal(includesTags, objects.Contains("tag"));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task Refusal_of_the_server_is_an_error(int version)
    {
        using var repository = CreateRepository(GitHashAlgorithm.Sha1);
        var session = await OpenAsync(repository, version);

        var error = await Assert.ThrowsAsync<GitServerException>(
            async () => await session.FetchAsync(new FetchRequest { Wants = [ObjectId.Parse(A)], IsDone = true }, Cancellation));

        Assert.Contains("not our ref", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Invalid_requests_are_refused_before_anything_is_sent()
    {
        using var repository = CreateRepository(GitHashAlgorithm.Sha1);
        var main = Resolve(repository, "main");
        var transport = new StatelessGitTransport(repository, 2);
        await using var connection = await transport.ConnectAsync(GitService.UploadPack, Cancellation);
        var session = await FetchSession.OpenAsync(connection, Cancellation);
        var valid = new FetchRequest { Wants = [main] };

        foreach (var request in new[]
        {
            new FetchRequest { Wants = [] },
            valid with { Depth = 0 },
            valid with { Depth = 1, Since = DateTimeOffset.UnixEpoch },
            valid with { Excluded = ["refs/heads/a\ndone"] },
            valid with { Haves = [ObjectId.Parse(new string('a', 64))] },
            valid with { Wants = [default] },
        })
        {
            await Assert.ThrowsAsync<ArgumentException>(async () => await session.FetchAsync(request, Cancellation));
        }

        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task Old_server_is_used_without_what_it_does_not_know()
    {
        var pack = "PACK, or almost"u8.ToArray();
        var transport = new InMemoryTransport(
            [.. Packet($"{A} HEAD\0ofs-delta\n"), .. Flush], new MemoryStream([.. Packet("NAK\n"), .. pack]));
        await using var connection = await transport.ConnectAsync(GitService.UploadPack, Cancellation);
        var session = await FetchSession.OpenAsync(connection, Cancellation);
        var request = new FetchRequest { Wants = [ObjectId.Parse(A)], IsDone = true };

        Assert.False(session.CanNegotiate);
        Assert.False(session.CanLimitDepth);
        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await session.FetchAsync(request with { Haves = [ObjectId.Parse(B)] }, Cancellation));
        await Assert.ThrowsAsync<GitException>(async () => await session.FetchAsync(request with { Depth = 1 }, Cancellation));
        Assert.Null(transport.Request);

        var response = await session.FetchAsync(request, Cancellation);

        // The pack is not multiplexed.
        Assert.Equal(pack, await ReadAsync(response.Pack!));
        Assert.Equal($"003cwant {A} ofs-delta\n00000009done\n", Encoding.UTF8.GetString(transport.Request!));
    }

    [Fact]
    public async Task Symbolic_references_and_tags_of_the_old_protocol_are_understood()
    {
        var transport = new InMemoryTransport(
            [
                .. Packet($"{A} HEAD\0symref=HEAD:refs/heads/a symref=X:Y agent=x\n"), .. Packet($"{A} refs/heads/a\n"),
                .. Packet($"{B} refs/tags/t\n"), .. Packet($"{A} refs/tags/t^{{}}\n"), .. Packet($"{A} refs/tags/u^{{}}\n"), .. Flush,
            ],
            Stream.Null);
        await using var connection = await transport.ConnectAsync(GitService.UploadPack, Cancellation);
        var session = await FetchSession.OpenAsync(connection, Cancellation);

        var (a, b) = (ObjectId.Parse(A), ObjectId.Parse(B));
        Assert.Equal(
            [new("HEAD", a, "refs/heads/a"), new("refs/heads/a", a), new("refs/tags/t", b, PeeledId: a)],
            await session.ListReferencesAsync(All, Cancellation));
    }

    [Theory]
    [InlineData("")]
    [InlineData("ls-refs")]
    [InlineData("fetch")]
    [InlineData("ls-refs|fetch|object-format=md5")]
    public async Task Unusable_server_is_refused(string capabilities) =>
        await Assert.ThrowsAnyAsync<GitException>(() => OpenV2Async(capabilities.Split('|'), []));

    [Theory]
    [InlineData("f")]
    [InlineData("fff")]
    [InlineData("000d")]
    [InlineData("000dversion")]
    public async Task Truncated_announcement_is_refused(string text)
    {
        var transport = new InMemoryTransport(Encoding.ASCII.GetBytes(text), Stream.Null);
        await using var connection = await transport.ConnectAsync(GitService.UploadPack, Cancellation);

        await Assert.ThrowsAsync<GitInvalidDataException>(async () => await FetchSession.OpenAsync(connection, Cancellation));
    }

    [Fact]
    public async Task Endless_answers_are_refused()
    {
        var empty = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("0004", 300_000)));
        var transport = new InMemoryTransport([.. Packet("version 2\n"), .. empty], Stream.Null);
        await using var connection = await transport.ConnectAsync(GitService.UploadPack, Cancellation);

        var error = await Assert.ThrowsAsync<GitInvalidDataException>(async () => await FetchSession.OpenAsync(connection, Cancellation));
        Assert.Contains("too many capabilities", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("A refs/heads/a|A refs/heads/a")]
    [InlineData("A")]
    [InlineData("A ")]
    [InlineData(" refs/heads/a")]
    [InlineData("0000000000000000000000000000000000000000 refs/heads/a")]
    [InlineData("0123 refs/heads/a")]
    [InlineData("unborn")]
    [InlineData("A refs/heads/a\nb")]
    [InlineData("A refs/heads/a\0b")]
    public async Task Malformed_references_are_refused(string lines)
    {
        var session = await OpenV2Async(["ls-refs", "fetch"], [.. lines.Split('|').SelectMany(l => Packet(l.Replace("A", A))), .. Flush]);

        await Assert.ThrowsAsync<GitInvalidDataException>(async () => await session.ListReferencesAsync(All, Cancellation));
    }

    [Theory]
    [InlineData("")]
    [InlineData("0000")]
    [InlineData("0001")]
    [InlineData("0002")]
    [InlineData("other|0000")]
    [InlineData("wanted-refs|0001|packfile|0000")]
    [InlineData("packfile-uris|0001|packfile|0000")]
    [InlineData("acknowledgments|ACK C|0000")]
    [InlineData("acknowledgments|ACK B other|0000")]
    [InlineData("acknowledgments|ACK|0000")]
    [InlineData("acknowledgments|other|0000")]
    [InlineData("acknowledgments|NAK")]
    [InlineData("acknowledgments|NAK|NAK|0000")]
    [InlineData("acknowledgments|ready|ready|0000")]
    [InlineData("acknowledgments|ACK B|NAK|0000")]
    [InlineData("acknowledgments|0001|acknowledgments|0000")]
    [InlineData("shallow-info|0001|shallow-info|0001|packfile|0000")]
    [InlineData("shallow-info|0001|acknowledgments|0001|packfile|0000")]
    [InlineData("shallow-info|shallow 12|0001|packfile|0000")]
    [InlineData("shallow-info|unshallow C|0001|packfile|0000")]
    [InlineData("shallow-info|deepen C|0001|packfile|0000")]
    public async Task Malformed_answers_are_refused(string packets)
    {
        var session = await OpenV2Async(["ls-refs", "fetch=shallow"], CreateResponse(packets));

        await Assert.ThrowsAsync<GitInvalidDataException>(async () => await session.FetchAsync(
            new FetchRequest { Wants = [ObjectId.Parse(A)], Haves = [ObjectId.Parse(B)] }, Cancellation));
    }

    [Theory]
    [InlineData("")]
    [InlineData("0000")]
    [InlineData("0001|NAK")]
    [InlineData("ACK C")]
    [InlineData("ACK B continue|NAK")]
    [InlineData("shallow C|NAK")]
    public async Task Malformed_answers_of_the_old_protocol_are_refused(string packets)
    {
        var transport = new InMemoryTransport(
            [.. Packet($"{A} HEAD\0multi_ack_detailed side-band-64k\n"), .. Flush], new MemoryStream(CreateResponse(packets)));
        await using var connection = await transport.ConnectAsync(GitService.UploadPack, Cancellation);
        var session = await FetchSession.OpenAsync(connection, Cancellation);

        await Assert.ThrowsAsync<GitInvalidDataException>(async () => await session.FetchAsync(
            new FetchRequest { Wants = [ObjectId.Parse(A)], Haves = [ObjectId.Parse(B)], IsDone = true }, Cancellation));
    }

    [Fact]
    public async Task Error_or_cut_in_the_pack_is_not_its_end()
    {
        foreach (var (end, message) in new[] { (Packet("\u0003out of memory\n"), "out of memory"), ([], "before the end") })
        {
            var session = await OpenV2Async(
                ["ls-refs", "fetch"], [.. Packet("packfile\n"), .. Packet("\u0002Counting\n"), .. Packet("\u0001PACK"), .. end]);
            var response = await session.FetchAsync(new FetchRequest { Wants = [ObjectId.Parse(A)], IsDone = true }, Cancellation);

            var error = await Assert.ThrowsAnyAsync<GitException>(() => ReadAsync(response.Pack!));

            Assert.Contains(message, error.Message, StringComparison.Ordinal);
            Assert.Equal(["Counting"], session.Messages.GetLines());
        }
    }

    [Fact]
    public async Task No_mutation_causes_a_crash()
    {
        var random = new Random(1);
        var responses = new[]
        {
            CreateResponse($"{A} HEAD symref-target:refs/heads/a|{B} refs/tags/t peeled:{A}|unborn X symref-target:Y|0000"),
            CreateResponse("acknowledgments|ACK B|ready|0001|shallow-info|shallow C|0001|packfile|\u0001PACK|0000"),
        };
        for (var i = 0; i < 20_000; i++)
        {
            var data = responses[i % 2].ToArray();
            for (var j = random.Next(1, 4); j > 0; j--)
            {
                data[random.Next(data.Length)] = (byte)random.Next(256);
            }

            var session = await OpenV2Async(["ls-refs=unborn", "fetch=shallow"], data[..random.Next(data.Length / 2, data.Length + 1)]);
            try
            {
                if (i % 2 == 0)
                {
                    await session.ListReferencesAsync(All, Cancellation);
                }
                else
                {
                    var request = new FetchRequest { Wants = [ObjectId.Parse(A)], Haves = [ObjectId.Parse(B)] };
                    if ((await session.FetchAsync(request, Cancellation)).Pack is { } pack)
                    {
                        await ReadAsync(pack);
                    }
                }
            }
            catch (GitException)
            {
                // Expected: what matters is that nothing else happens.
            }
        }
    }

    /// <summary>Six commits, one minute apart, and an annotated tag on the third one.</summary>
    private static TestRepository CreateRepository(GitHashAlgorithm algorithm)
    {
        var repository = new TestRepository(algorithm);
        var text = new StringBuilder();
        for (var i = 1; i <= 6; i++)
        {
            for (var line = 0; line < 100; line++)
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"line {i} {line}");
            }

            File.WriteAllText(Path.Combine(repository.Path, "file"), text.ToString());
            repository.Environment["GIT_COMMITTER_DATE"] = $"{1700000000 + (i * 100)} +0000";
            repository.Git("add", ".");
            repository.Git("commit", "-q", "-m", $"commit {i}");
            if (i == 3)
            {
                repository.Git("tag", "-a", "-m", "tag", "v1");
            }
        }

        return repository;
    }

    private static ObjectId Resolve(TestRepository repository, string revision) => ObjectId.Parse(repository.Git("rev-parse", revision));

    private static async Task<FetchSession> OpenAsync(TestRepository repository, int version) => await FetchSession.OpenAsync(
        await new StatelessGitTransport(repository, version).ConnectAsync(GitService.UploadPack, Cancellation), Cancellation);

    private static async Task<FetchSession> OpenV2Async(string[] capabilities, byte[] response)
    {
        byte[] advertisement = [.. Packet("version 2\n"), .. capabilities.Where(c => c.Length > 0).SelectMany(c => Packet($"{c}\n")), .. Flush];
        var connection = await new InMemoryTransport(advertisement, new MemoryStream(response)).ConnectAsync(GitService.UploadPack, Cancellation);
        return await FetchSession.OpenAsync(connection, Cancellation);
    }

    /// <summary>Lets Git check the pack and complete it with the bases that it lacks.</summary>
    private static async Task ReceiveAsync(TestRepository repository, FetchResponse response) =>
        repository.GitWithInput(await ReadAsync(response.Pack!), "index-pack", "--stdin", "--fix-thin", "--strict");

    private static void SetShallow(TestRepository repository, IEnumerable<ObjectId> commits) =>
        File.WriteAllText(Path.Combine(repository.Path, ".git", "shallow"), string.Concat(commits.Select(c => $"{c}\n")));

    private static async Task<byte[]> ReadAsync(PipeReader input)
    {
        using var output = new MemoryStream();
        await input.CopyToAsync(output, Cancellation);
        return output.ToArray();
    }

    private static byte[] Flush => "0000"u8.ToArray();

    /// <summary>Packets separated by "|", where A, B and C at the start of a word are replaced by IDs.</summary>
    private static byte[] CreateResponse(string packets) =>
        [.. packets.Split('|', StringSplitOptions.RemoveEmptyEntries).SelectMany(p => p.StartsWith("000", StringComparison.Ordinal)
            ? Encoding.UTF8.GetBytes(p)
            : Packet(string.Join(' ', p.Split(' ').Select(w => w switch { "B" => B, "C" => C, _ => w })) + "\n"))];

    private static byte[] Packet(string text)
    {
        var data = Encoding.UTF8.GetBytes(text);
        return [.. Encoding.ASCII.GetBytes((data.Length + 4).ToString("x4", CultureInfo.InvariantCulture)), .. data];
    }
}
