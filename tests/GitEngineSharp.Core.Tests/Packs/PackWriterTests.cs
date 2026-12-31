using System.IO.Pipelines;
using System.Text;
using GitEngineSharp.Hashing;
using GitEngineSharp.Objects;
using GitEngineSharp.Packs;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.Packs;

public class PackWriterTests
{
    // Sizes around the limits of the size encoding and of the buffers.
    private static readonly int[] Sizes =
        [0, 1, 15, 16, 2047, 2048, 16_383, 16_384, 16_385, 65_536, 262_143, 262_144, 3_000_000];

    [Theory]
    [InlineData(GitHashAlgorithm.Sha1)]
    [InlineData(GitHashAlgorithm.Sha256)]
    public async Task Git_accepts_the_pack_and_finds_every_object(GitHashAlgorithm algorithm)
    {
        using var repository = new TestRepository(algorithm);
        var random = new Random(1);

        // Compressible or not.
        var blobs = Sizes
            .SelectMany(size => new[] { CreateContent(random, size), new byte[size] })
            .Select(content => GitBlob.Create(content, algorithm))
            .DistinctBy(blob => blob.Id)
            .ToList();
        var tree = GitTree.Create(blobs.Select((b, i) => new GitTreeEntry($"file{i}", GitFileMode.File, b.Id)), algorithm);
        var identity = new GitIdentity("A", "a@x", DateTimeOffset.UnixEpoch);
        var commit = GitCommit.Create(tree.Id, [], identity, identity, "Test");
        GitObject[] objects = [commit, tree, .. blobs];

        var pack = await WriteAsync([.. objects.Select(ObjectSource.FromObject)], algorithm);

        repository.Run(pack, "index-pack", "--strict", "--stdin");
        repository.Git("fsck", "--strict", "--full", $"{commit.Id}");
        Assert.Equal(objects.Length, repository.Git("cat-file", "--batch-all-objects", "--batch-check").Split('\n').Length);
        foreach (var blob in blobs)
        {
            Assert.Equal(blob.Content.ToArray(), repository.Run([], "cat-file", "blob", $"{blob.Id}"));
        }
    }

    [Fact]
    public async Task Git_accepts_an_empty_pack()
    {
        using var repository = new TestRepository();

        var pack = await WriteAsync([]);

        Assert.Equal(32, pack.Length);
        repository.Run(pack, "index-pack", "--strict", "--stdin");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1000)]
    [InlineData(int.MaxValue)]
    public async Task Streams_give_the_same_pack_as_memory(int readSize)
    {
        var content = CreateContent(new Random(2), 100_000);
        var blob = GitBlob.Create(content);
        var opened = 0;
        var source = ObjectSource.FromStream(blob.Id, content.Length, _ =>
        {
            opened++;
            return ValueTask.FromResult<Stream>(new SlowStream(content, readSize));
        });

        using var repository = new TestRepository();
        repository.Run(await WriteAsync([source]), "index-pack", "--strict", "--stdin");

        Assert.Equal(1, opened);
        Assert.Equal(content, repository.Run([], "cat-file", "blob", $"{blob.Id}"));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public async Task Stream_of_another_length_is_refused(int difference)
    {
        var content = new byte[50_000];
        var id = GitBlob.Create(content).Id;
        var source = ObjectSource.FromStream(
            id, content.Length, _ => ValueTask.FromResult<Stream>(new MemoryStream(new byte[content.Length + difference])));

        await Assert.ThrowsAsync<IOException>(() => WriteAsync([source]));
    }

    [Fact]
    public async Task Content_changed_after_its_id_was_computed_is_refused()
    {
        var content = new byte[1000];
        var blob = GitBlob.Create(content);
        content[500] = 1;

        await Assert.ThrowsAsync<IOException>(() => WriteAsync([ObjectSource.FromObject(blob)]));
    }

    [Fact]
    public async Task Writing_stops_when_the_reader_stops()
    {
        var blob = GitBlob.Create(CreateContent(new Random(3), 1_000_000));
        var pipe = new Pipe();
        await pipe.Reader.CompleteAsync();

        await Assert.ThrowsAsync<IOException>(
            async () => await PackWriter.WriteAsync(
                pipe.Writer, [ObjectSource.FromObject(blob)], GitHashAlgorithm.Sha1, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_slow_reader_limits_what_is_buffered()
    {
        var blob = GitBlob.Create(CreateContent(new Random(4), 5_000_000));
        var pipe = new Pipe();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        var writing = PackWriter.WriteAsync(pipe.Writer, [ObjectSource.FromObject(blob)], GitHashAlgorithm.Sha1, cancellation.Token).AsTask();
        var read = await pipe.Reader.ReadAsync(cancellation.Token);

        Assert.False(writing.IsCompleted);
        Assert.InRange(read.Buffer.Length, 1, 128 * 1024);

        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => writing);
    }

    [Fact(Explicit = true)] // Too long for pull requests: run by the scheduled workflow.
    public async Task Object_larger_than_4_gigabytes()
    {
        const long Length = (4L << 30) + 12345;
        var cancellationToken = TestContext.Current.CancellationToken;
        using var hasher = new ObjectHasher(GitHashAlgorithm.Sha1);
        ObjectHeader.Append(hasher, GitObjectType.Blob, Length);
        var buffer = new byte[1 << 20];
        using (var content = new PatternStream(Length))
        {
            int read;
            while ((read = await content.ReadAsync(buffer, cancellationToken)) > 0)
            {
                hasher.Append(buffer.AsSpan(0, read));
            }
        }

        var id = hasher.Finish();
        using var repository = new TestRepository();
        var path = Path.Combine(repository.Root, "large.pack");
        await using (var file = File.Create(path))
        {
            var output = PipeWriter.Create(file);
            await PackWriter.WriteAsync(
                output,
                [ObjectSource.FromStream(id, Length, _ => ValueTask.FromResult<Stream>(new PatternStream(Length)))],
                GitHashAlgorithm.Sha1,
                cancellationToken);
            await output.CompleteAsync();
        }

        repository.Git("index-pack", "--strict", path);
        Assert.Contains($"{id} blob   {Length} ", repository.Git("verify-pack", "-v", path), StringComparison.Ordinal);
    }

    internal static async Task<byte[]> WriteAsync(IReadOnlyCollection<ObjectSource> objects, GitHashAlgorithm algorithm = GitHashAlgorithm.Sha1)
    {
        using var stream = new MemoryStream();
        var output = PipeWriter.Create(stream, new StreamPipeWriterOptions(leaveOpen: true));
        var checksum = await PackWriter.WriteAsync(output, objects, algorithm, TestContext.Current.CancellationToken);
        await output.CompleteAsync();
        var pack = stream.ToArray();
        Assert.Equal(checksum, new ObjectId(pack.AsSpan(pack.Length - checksum.ByteLength)));
        return pack;
    }

    private static byte[] CreateContent(Random random, int size)
    {
        var content = new byte[size];
        random.NextBytes(content);
        return content;
    }

    private sealed class SlowStream(byte[] content, int readSize) : MemoryStream(content)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            base.ReadAsync(buffer[..Math.Min(readSize, buffer.Length)], cancellationToken);
    }

    /// <summary>A long content that costs no memory.</summary>
    private sealed class PatternStream(long length) : Stream
    {
        private static readonly byte[] Pattern = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Range(0, 20_000).Select(i => $"{i:00000}\n")));

        private long _position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => length;

        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var start = (int)(_position % Pattern.Length);
            var count = (int)Math.Min(Math.Min(buffer.Length, Pattern.Length - start), length - _position);
            Pattern.AsSpan(start, count).CopyTo(buffer);
            _position += count;
            return count;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.FromResult(Read(buffer.Span));

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
