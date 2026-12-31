using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using GitEngineSharp.Protocol;

namespace GitEngineSharp.Core.Tests.Protocol;

public class ProtocolTests
{
    private const string A = "0123456789abcdef0123456789abcdef01234567";
    private const string B = "89abcdef0123456789abcdef0123456789abcdef";
    private const string All = "report-status report-status-v2 delete-refs side-band-64k atomic agent=git/2";

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Advertisement_gives_references_and_capabilities()
    {
        var server = await ReadAdvertisementAsync(
            Packet("version 1\n"), Packet($"{A} refs/heads/main\0 {All} symref=HEAD:refs/heads/main symref=X:Y\n"), Packet($"{B} refs/tags/t"),
            Packet($"{A} refs/tags/t^{{}}\n"), Packet($"{B} .have\n"), Packet($"{A} .have\n"), Packet($"shallow {A}\n"), Flush);

        Assert.Equal(["refs/heads/main", "refs/tags/t", "refs/tags/t^{}"], server.References.Keys.Select(k => k.ToString()));
        Assert.Equal(A, server.References["refs/heads/main"].ToString());
        Assert.True(server.Capabilities.Contains("atomic"));
        Assert.True(server.Capabilities.Contains("agent"));
        Assert.Equal("git/2", server.Capabilities.GetValue("agent"));
        Assert.False(server.Capabilities.Contains("report"));
        Assert.Null(server.Capabilities.GetValue("atomic"));
    }

    [Fact]
    public async Task Empty_repository_still_gives_its_algorithm()
    {
        var server = await ReadAdvertisementAsync(
            Packet($"{new string('0', 64)} capabilities^{{}}\0{All} object-format=sha256\n"), Flush);

        Assert.Empty(server.References);
        Assert.Equal(GitHashAlgorithm.Sha256, server.Algorithm);
    }

    [Theory]
    [InlineData("")]
    [InlineData("00")]
    [InlineData("zzzz")]
    [InlineData("+123")]
    [InlineData(" 12a")]
    [InlineData("0003")]
    [InlineData("fff1")]
    [InlineData("ffff")]
    [InlineData("0001")]
    [InlineData("0002")]
    [InlineData("0004")]
    [InlineData("0010abc")]
    [InlineData("0006a\n0000")]
    [InlineData("003f0123456789abcdef0123456789abcdef01234567 refs/heads/main\0a\n")]
    [InlineData("003d0000000000000000000000000000000000000000 refs/heads/main\n0000")]
    [InlineData("00400123456789abcdef0123456789abcdef01234567 a\0object-format=md50000")]
    public async Task Malformed_advertisements_are_refused(string text) =>
        await Assert.ThrowsAsync<GitInvalidDataException>(() => ReadAdvertisementAsync(Encoding.UTF8.GetBytes(text)));

    [Fact]
    public async Task Repeated_or_excessive_references_are_refused()
    {
        var line = Packet($"{A} refs/heads/main\n");

        await Assert.ThrowsAsync<GitInvalidDataException>(() => ReadAdvertisementAsync(line, line, Flush));
        await Assert.ThrowsAsync<GitInvalidDataException>(async () => await ReferenceAdvertisement.ReadAsync(
            CreateReader([.. line, .. Packet($"{A} refs/heads/other\n"), .. Flush]), Cancellation, maxLength: 100));
    }

    [Fact]
    public async Task Server_error_is_reported_and_neutralized()
    {
        var error = await Assert.ThrowsAsync<GitServerException>(() => ReadAdvertisementAsync(Packet("ERR no\u001b[2J access\n")));

        Assert.Equal("The server reported an error: no?[2J access", error.Message);
    }

    [Fact]
    public async Task Only_known_capabilities_are_requested()
    {
        Assert.Equal(
            $"{Null} {A} refs/heads/a\0 report-status-v2 side-band-64k agent=GitEngineSharp",
            await GetFirstLineAsync(All, new PushCommand("refs/heads/a", default, ObjectId.Parse(A))));
        Assert.Equal(
            $"{Null} {A} refs/heads/a\0 report-status object-format=sha1",
            await GetFirstLineAsync("report-status ofs-delta push-options object-format=sha1", new PushCommand("refs/heads/a", default, ObjectId.Parse(A))));
        Assert.Equal(
            $"{Null} {A} refs/heads/a\0 report-status atomic",
            await GetFirstLineAsync(
                "report-status atomic",
                new PushCommand("refs/heads/a", default, ObjectId.Parse(A)),
                new PushCommand("refs/heads/b", default, ObjectId.Parse(A))));
    }

    [Fact]
    public async Task Push_is_abandoned_if_the_server_lacks_a_needed_capability()
    {
        var create = new PushCommand("refs/heads/a", default, ObjectId.Parse(A));

        await Assert.ThrowsAsync<GitException>(() => GetFirstLineAsync("atomic", create));
        await Assert.ThrowsAsync<GitException>(() => GetFirstLineAsync("report-status", create, create with { Name = "refs/heads/b" }));
        await Assert.ThrowsAsync<GitException>(() => GetFirstLineAsync("report-status", new PushCommand("refs/heads/a", ObjectId.Parse(A), default)));
    }

    [Fact]
    public async Task Invalid_commands_are_refused()
    {
        var create = new PushCommand("refs/heads/a", default, ObjectId.Parse(A));

        await Assert.ThrowsAsync<ArgumentException>(() => GetFirstLineAsync(All));
        await Assert.ThrowsAsync<ArgumentException>(() => GetFirstLineAsync(All, create, create));
        await Assert.ThrowsAsync<ArgumentException>(() => GetFirstLineAsync(All, create with { Name = "refs/heads/a\0b" }));
        await Assert.ThrowsAsync<ArgumentException>(() => GetFirstLineAsync(All, create with { Name = "refs/heads/a\nb" }));
        await Assert.ThrowsAsync<ArgumentException>(() => GetFirstLineAsync(All, create with { Name = $"refs/heads/{new string('a', 5000)}" }));
        await Assert.ThrowsAsync<ArgumentException>(() => GetFirstLineAsync(All, create with { NewId = default }));
        await Assert.ThrowsAsync<ArgumentException>(() => GetFirstLineAsync(All, create with { NewId = ObjectId.Null(GitHashAlgorithm.Sha256) }));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(65515)]
    public async Task Report_can_be_split_anywhere_among_bands(int size)
    {
        byte[] report =
        [
            .. Packet("unpack ok\n"), .. Packet("ok refs/heads/a\n"), .. Packet($"option refname refs/heads/x\n"), .. Packet($"option new-oid {B}\n"),
            .. Packet("option forced-update\n"), .. Packet("ok refs/heads/a\n"), .. Packet("option refname refs/heads/y\n"),
            .. Packet("ng refs/heads/b not allowed\u202e\n"), .. Flush,
        ];
        var messages = new ServerMessages();
        var response = report.Chunk(size)
            .SelectMany(chunk => Packet([1, .. chunk]).Concat(Packet([2, .. "50%\r100%\nhint\u001b\n"u8])))
            .Concat(Flush).ToArray();

        var result = await ReadReportAsync(response, messages);

        Assert.Null(result.UnpackError);
        Assert.Null(result.Commands[0].Error);
        Assert.Equal(
            [new PushRewrite("refs/heads/x", null, ObjectId.Parse(B)), new PushRewrite("refs/heads/y", null, null)],
            result.Commands[0].Rewrites);
        Assert.Equal("not allowed?", result.Commands[1].Error);
        Assert.Equal(["100%", "hint?"], messages.GetLines().Take(2));
    }

    [Theory]
    [InlineData("unpack ok|ok refs/heads/a")]
    [InlineData("unpack ok|ok refs/heads/a|ok refs/heads/other|ok refs/heads/b")]
    [InlineData("ok refs/heads/a|ok refs/heads/b")]
    [InlineData("unpack ok|option refname x|ok refs/heads/a|ok refs/heads/b")]
    [InlineData("unpack ok|ok refs/heads/a|option new-oid x|ok refs/heads/b")]
    [InlineData("unpack ok|ok refs/heads/a|option refname ../../x|ok refs/heads/b")]
    [InlineData("unpack ok|no refs/heads/a|ok refs/heads/b")]
    [InlineData("")]
    public async Task Reports_that_do_not_match_the_request_are_refused(string lines)
    {
        byte[] report = [.. lines.Split('|').SelectMany(line => Packet(line)), .. Flush];

        await Assert.ThrowsAsync<GitInvalidDataException>(() => ReadReportAsync([.. Packet([1, .. report]), .. Flush], new ServerMessages()));
    }

    [Fact]
    public async Task Fatal_error_of_the_server_interrupts_the_reading()
    {
        var error = await Assert.ThrowsAsync<GitServerException>(
            () => ReadReportAsync(Packet([3, .. "disk full\n"u8]), new ServerMessages()));

        Assert.Equal("The server reported an error: disk full", error.Message);
    }

    [Fact]
    public async Task What_follows_a_complete_report_cannot_hide_it()
    {
        byte[] report =
            [.. Packet([1, .. Packet("unpack ok"), .. Packet("ok refs/heads/a"), .. Packet("ok refs/heads/b"), .. Flush]), .. Packet([2, .. "bye\n"u8])];
        var messages = new ServerMessages();
        byte[][] ends = [[], Flush, "00"u8.ToArray(), Packet([3, .. "late"u8]), [.. Packet([1, .. "more"u8]), .. Flush]];
        foreach (var end in ends)
        {
            Assert.All((await ReadReportAsync([.. report, .. end], messages)).Commands, c => Assert.Null(c.Error));
        }

        Assert.Equal(ends.Length, messages.GetLines().Count(line => line == "bye"));
        Assert.Contains("The server reported an error: late", messages.GetLines());
    }

    [Fact]
    public async Task Push_goes_through_the_transport_contract()
    {
        byte[] report = [.. Packet([1, .. Packet("unpack ok"), .. Packet("ok refs/heads/a"), .. Flush]), .. Flush];
        using var response = new MemoryStream(report);
        var transport = new InMemoryTransport([.. Packet($"{A} refs/heads/a\0{All}"), .. Flush], response);

        await using var connection = await transport.ConnectAsync(GitService.ReceivePack, Cancellation);
        var server = await ReferenceAdvertisement.ReadAsync(new PacketReader(connection.Advertisement), Cancellation);
        var request = PushRequest.Create(server, [new("refs/heads/a", server.References["refs/heads/a"], ObjectId.Parse(B))], []);
        var result = await PushReport.ReadAsync(
            await connection.ExchangeAsync(request.WriteAsync, Cancellation), request, new ServerMessages(), Cancellation);

        Assert.Null(Assert.Single(result.Commands).Error);
        Assert.Equal(GitService.ReceivePack, transport.Service);
        var command = Packet($"{A} {B} refs/heads/a\0 report-status-v2 side-band-64k agent=GitEngineSharp");
        Assert.Equal([.. command, .. Flush], transport.Request![..(command.Length + 4)]);
        Assert.Equal("PACK"u8, transport.Request.AsSpan(command.Length + 4, 4));
    }

    [Fact]
    public async Task Cancellation_after_a_complete_report_does_not_hide_it()
    {
        var pipe = new Pipe();
        await pipe.Writer.WriteAsync(Packet([1, .. Packet("unpack ok"), .. Packet("ok refs/heads/a"), .. Flush]), Cancellation);
        var request = await CreateRequestAsync(All, new PushCommand("refs/heads/a", default, ObjectId.Parse(A)));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);

        // The server applied the push, then a slow hook keeps the connection open.
        var reading = PushReport.ReadAsync(pipe.Reader, request, new ServerMessages(), cancellation.Token).AsTask();
        await Task.Delay(50, Cancellation);
        Assert.False(reading.IsCompleted);
        await cancellation.CancelAsync();

        Assert.Null(Assert.Single((await reading).Commands).Error);
    }

    [Fact]
    public async Task Report_is_bounded()
    {
        var line = Packet($"option refname refs/{new string('a', 60_000)}");
        byte[] pair = [.. Packet("ok refs/heads/a"), .. line];
        var report = Packet("unpack ok").Concat(Enumerable.Repeat(pair, 400).SelectMany(p => p)).ToArray();
        byte[] response = [.. report.Chunk(65_000).SelectMany(c => Packet([1, .. c]))];

        var error = await Assert.ThrowsAsync<GitInvalidDataException>(() => ReadReportAsync(response, new ServerMessages()));

        Assert.Contains("too long", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Very_large_push_is_reported_quickly()
    {
        var names = Enumerable.Range(0, 100_000).Select(i => $"refs/tags/{i}").ToList();
        var request = await CreateRequestAsync(All, [.. names.Select(n => new PushCommand(n, default, ObjectId.Parse(A)))]);
        var report = Packet("unpack ok").Concat(names.SelectMany(n => Packet($"ok {n}\n"))).Concat(Flush);
        byte[] response = [.. report.Chunk(65_000).SelectMany(c => Packet([1, .. c])), .. Flush];
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var result = await PushReport.ReadAsync(
            PipeReader.Create(new ReadOnlySequence<byte>(response)), request, new ServerMessages(), Cancellation);

        // Far from the minutes that a quadratic search would take, even on a slow machine.
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 20);
        Assert.Equal(names.Count, result.Commands.Count(c => c.Error is null));
    }

    [Fact]
    public void Messages_are_bounded()
    {
        var messages = new ServerMessages();
        for (var i = 0; i < 100; i++)
        {
            messages.Append(Encoding.ASCII.GetBytes(new string('a', 999) + "\n"));
        }

        var lines = messages.GetLines();

        Assert.InRange(lines.Sum(l => l.Length), 1, ServerMessages.MaxLength + 20);
        Assert.Equal("[truncated]", lines[^1]);
    }

    [Fact]
    public async Task No_mutation_causes_a_crash_or_a_loop()
    {
        byte[] advertisement =
        [
            .. Packet("version 1\n"), .. Packet($"{A} refs/heads/main\0 {All} object-format=sha1\n"), .. Packet($"{B} refs/tags/t\n"),
            .. Packet($"{B} .have\n"), .. Packet($"shallow {A}\n"), .. Flush,
        ];
        byte[] report =
        [
            .. Packet("unpack ok\n"), .. Packet("ok refs/heads/a\n"), .. Packet($"option new-oid {B}\n"), .. Packet("ng refs/heads/b no\n"), .. Flush,
        ];
        byte[] response = [.. Packet([2, .. "text\r\n"u8]), .. report.Chunk(20).SelectMany(c => Packet([1, .. c])), .. Flush];
        var random = new Random(1);
        var accepted = 0;
        for (var i = 0; i < 20_000; i++)
        {
            accepted += await IsAcceptedAsync(() => ReadAdvertisementAsync(Mutate(random, advertisement))) ? 1 : 0;
            accepted += await IsAcceptedAsync(() => ReadReportAsync(Mutate(random, response), new ServerMessages())) ? 1 : 0;
        }

        // Some mutations are harmless: the test would prove nothing if everything were refused at the first byte.
        Assert.InRange(accepted, 100, 39_000);
    }

    private static string Null => new('0', 40);

    private static byte[] Flush => "0000"u8.ToArray();

    private static byte[] Packet(string text) => Packet(Encoding.UTF8.GetBytes(text));

    private static byte[] Packet(byte[] data)
    {
        var writer = new ArrayBufferWriter<byte>();
        PacketWriter.WritePacket(writer, data);
        return writer.WrittenSpan.ToArray();
    }

    private static PacketReader CreateReader(byte[] data) => new(PipeReader.Create(new ReadOnlySequence<byte>(data)));

    private static Task<ReferenceAdvertisement> ReadAdvertisementAsync(params byte[][] packets) =>
        ReferenceAdvertisement.ReadAsync(CreateReader([.. packets.SelectMany(p => p)]), Cancellation).AsTask();

    private static async Task<PushReport> ReadReportAsync(byte[] response, ServerMessages messages)
    {
        var request = await CreateRequestAsync(
            All,
            new PushCommand("refs/heads/a", default, ObjectId.Parse(A)),
            new PushCommand("refs/heads/b", default, ObjectId.Parse(A)));
        return await PushReport.ReadAsync(PipeReader.Create(new ReadOnlySequence<byte>(response)), request, messages, Cancellation);
    }

    private static async Task<PushRequest> CreateRequestAsync(string capabilities, params PushCommand[] commands) =>
        PushRequest.Create(await ReadAdvertisementAsync(Packet($"{Null} capabilities^{{}}\0{capabilities}"), Flush), commands, []);

    private static async Task<string> GetFirstLineAsync(string capabilities, params PushCommand[] commands)
    {
        var request = await CreateRequestAsync(capabilities, commands);
        using var stream = new MemoryStream();
        var output = PipeWriter.Create(stream);
        await request.WriteAsync(output, Cancellation);
        await output.FlushAsync(Cancellation);
        return Encoding.UTF8.GetString((await CreateReader(stream.ToArray()).ReadAsync(Cancellation)).Line);
    }

    private static async Task<bool> IsAcceptedAsync(Func<Task> action)
    {
        try
        {
            await action();
            return true;
        }
        catch (GitException)
        {
            return false;
        }
    }

    private static byte[] Mutate(Random random, byte[] data)
    {
        var result = data.ToList();
        for (var i = random.Next(1, 4); i > 0 && result.Count > 0; i--)
        {
            var position = random.Next(result.Count);
            switch (random.Next(5))
            {
                case 0:
                    result[position] = (byte)random.Next(256);
                    break;
                case 1:
                    result[position] ^= (byte)(1 << random.Next(8));
                    break;
                case 2:
                    result.RemoveRange(position, Math.Min(random.Next(1, 20), result.Count - position));
                    break;
                case 3:
                    result.InsertRange(position, result.GetRange(position, Math.Min(random.Next(1, 60), result.Count - position)));
                    break;
                default:
                    result.RemoveRange(position, result.Count - position);
                    break;
            }
        }

        return [.. result];
    }
}
