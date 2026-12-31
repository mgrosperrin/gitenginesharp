using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipelines;
using System.Text;
using GitEngineSharp.Objects;
using GitEngineSharp.Packs;
using GitEngineSharp.Repositories;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.Packs;

public class PackReaderTests
{
    private const GitHashAlgorithm Sha1 = GitHashAlgorithm.Sha1;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(GitHashAlgorithm.Sha1, true)]
    [InlineData(GitHashAlgorithm.Sha1, false)]
    [InlineData(GitHashAlgorithm.Sha256, true)]
    [InlineData(GitHashAlgorithm.Sha256, false)]
    public async Task Objects_of_a_pack_made_by_git_are_read_identically(GitHashAlgorithm algorithm, bool usesOffsets)
    {
        using var repository = CreateHistory(algorithm);
        var pack = CreatePack(repository, "main\nv1", usesOffsets ? ["--delta-base-offset"] : []);

        var (entries, _, storage) = await ReadAsync(pack, algorithm);

        // Same positions, IDs and CRC as in the index that Git makes.
        var folder = Path.Combine(repository.Root, "copy.pack");
        await File.WriteAllBytesAsync(folder, pack, Cancellation);
        repository.Git("index-pack", folder);
        var index = Encoding.ASCII.GetString(repository.Run(await File.ReadAllBytesAsync(Path.ChangeExtension(folder, "idx"), Cancellation), "show-index"));
        Assert.Equal(
            index.TrimEnd('\n').Split('\n').Order(StringComparer.Ordinal),
            entries.Select(e => string.Create(CultureInfo.InvariantCulture, $"{e.Offset} {e.Id} ({e.Crc:x8})")).Order(StringComparer.Ordinal));

        // The history has enough versions of the same files for Git to use deltas.
        var kinds = entries.Select(e => PackReader.ReadHeader(storage, e.Offset, algorithm).Header.Kind).ToList();
        Assert.True(kinds.Count(k => k == (usesOffsets ? PackEntryKind.OffsetDelta : PackEntryKind.ReferenceDelta)) > 50);
        using var reader = CreateReader(storage, algorithm, entries);
        foreach (var entry in entries)
        {
            var value = reader.Read(entry.Offset, Cancellation);
            Assert.Equal(entry.Id, ObjectHeader.ComputeId(value.Type, value.Content.Span, algorithm));
        }
    }

    [Theory]
    [InlineData(GitHashAlgorithm.Sha1)]
    [InlineData(GitHashAlgorithm.Sha256)]
    public async Task Thin_pack_is_completed_so_that_git_accepts_it(GitHashAlgorithm algorithm)
    {
        using var repository = CreateHistory(algorithm);
        var pack = CreatePack(repository, "HEAD\n^HEAD~1", ["--thin", "--delta-base-offset"]);
        await Assert.ThrowsAsync<GitInvalidDataException>(() => ReadAsync(pack, algorithm));
        var requested = new List<ObjectId>();

        var (entries, checksum, storage) = await ReadAsync(pack, algorithm, findExternal: (id, _) =>
        {
            requested.Add(id);
            var type = Enum.Parse<GitObjectType>(repository.Git("cat-file", "-t", id.ToString()), ignoreCase: true);
            return ValueTask.FromResult<PackObject?>(new PackObject(type, repository.Run([], "cat-file", type.ToString().ToLowerInvariant(), id.ToString())));
        });

        Assert.NotEmpty(requested);
        Assert.Equal(requested, entries.TakeLast(requested.Count).Select(e => e.Id));
        var file = Path.Combine(repository.Root, "completed.pack");
        await File.WriteAllBytesAsync(file, GetBytes(storage), Cancellation);
        Assert.EndsWith(checksum.ToString(), repository.Git("index-pack", "--strict", file), StringComparison.Ordinal);
        var index = Encoding.ASCII.GetString(repository.Run(await File.ReadAllBytesAsync(Path.ChangeExtension(file, "idx"), Cancellation), "show-index"));
        Assert.All(entries, e => Assert.Contains(string.Create(CultureInfo.InvariantCulture, $"{e.Offset} {e.Id} ({e.Crc:x8})\n"), index, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Pack_can_arrive_in_any_pieces_and_what_follows_is_left()
    {
        using var repository = CreateHistory(Sha1);
        var pack = CreatePack(repository, "main\nv1", []);
        var expected = (await ReadAsync(pack)).Entries;
        foreach (var size in new[] { 1, 13, 4096 })
        {
            var reader = PipeReader.Create(CreateSequence([.. pack, .. "next"u8], size));

            var (entries, _) = await PackIndexer.ReadAsync(reader, new MemoryPackStorage(), Sha1, null, PackLimits.Default, Cancellation);

            Assert.Equal(expected, entries);
            var rest = await reader.ReadAsync(Cancellation);
            Assert.Equal("next"u8, rest.Buffer.ToArray());
        }
    }

    [Fact]
    public async Task Empty_pack_and_empty_object_are_read()
    {
        Assert.Empty((await ReadAsync(new PackBuilder().Build())).Entries);

        var builder = new PackBuilder();
        builder.Add(GitObjectType.Blob, []);
        var (entries, _, storage) = await ReadAsync(builder.Build());

        Assert.Equal("e69de29bb2d1d6434b8b29ae775ad8c2e48c5391", Assert.Single(entries).Id.ToString());
        using var reader = CreateReader(storage, Sha1, entries);
        Assert.True(reader.Read(PackIndexer.HeaderLength, Cancellation).Content.IsEmpty);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Deepest_chain_is_read_with_little_memory(bool usesOffsets, bool startsWithLeaf)
    {
        // Two deltas on each object, only one of which has others. A naive order would hold 4,000 contents of 5 KB.
        const int Length = 5_000;
        var builder = new PackBuilder();
        var position = builder.Add(GitObjectType.Blob, new byte[Length]);
        var content = new byte[Length + (2 * PackLimits.MaxDepth)];
        content.AsSpan(Length).Fill((byte)'a');
        var totalLength = 0L;
        for (var i = 0; i < PackLimits.MaxDepth; i++)
        {
            var length = Length + (2 * i);
            var id = ObjectHeader.ComputeId(GitObjectType.Blob, content.AsSpan(0, length), Sha1);
            var leaf = PackBuilder.CreateAppendingDelta(length, BitConverter.GetBytes(i));
            var next = PackBuilder.CreateAppendingDelta(length, "aa"u8);
            var positions = (startsWithLeaf ? new[] { leaf, next } : [next, leaf])
                .Select(d => usesOffsets ? builder.AddDelta(position, d) : builder.AddDelta(id, d)).ToList();
            position = positions[startsWithLeaf ? 1 : 0];
            totalLength += (3 * length) + 10;
        }

        // With offsets, the order is always right: nothing is rebuilt.
        var limits = new PackLimits(100_000, MaxHeldLength: 500_000, usesOffsets ? totalLength : 30 * totalLength);
        var (entries, _, storage) = await ReadAsync(builder.Build(), limits: limits);

        Assert.Equal((2 * PackLimits.MaxDepth) + 1, entries.Select(e => e.Id).Distinct().Count());
        using var reader = CreateReader(storage, Sha1, entries);
        Assert.Equal(content, reader.Read(position, Cancellation).Content.ToArray());

        // One more level.
        builder.AddDelta(position, PackBuilder.CreateAppendingDelta(content.Length, "x"u8));
        await AssertRefusedAsync(builder.Build(), "too long");
    }

    [Theory]
    [InlineData(0, 1, 2, 3)]
    [InlineData(3, 2, 1, 0)]
    [InlineData(2, 3, 1, 0)]
    [InlineData(1, 3, 0, 2)]
    public async Task Copies_of_an_object_do_not_form_a_cycle(params int[] order)
    {
        // "b" is made from "a" or from "c", but "c" is only made from "b".
        var (a, b, c) = ("a"u8.ToArray(), "ab"u8.ToArray(), "abc"u8.ToArray());
        var ids = new[] { a, b, c }.Select(x => ObjectHeader.ComputeId(GitObjectType.Blob, x, Sha1)).ToArray();
        var builder = new PackBuilder();
        Action[] additions =
        [
            () => builder.Add(GitObjectType.Blob, a),
            () => builder.AddDelta(ids[0], PackBuilder.CreateAppendingDelta(1, "b"u8)),
            () => builder.AddDelta(ids[1], PackBuilder.CreateAppendingDelta(2, "c"u8)),
            () => builder.AddDelta(ids[2], [3, 2, 0x90, 2]),
        ];
        foreach (var i in order)
        {
            additions[i]();
        }

        using var store = new MemoryObjectStore(Sha1);
        var pack = await store.ReceiveAsync(
            PipeReader.Create(new ReadOnlySequence<byte>(builder.Build())), PackLimits.Default, Cancellation);
        store.Add(pack, ids, new HashSet<ObjectId>());

        Assert.Equal([a, b, c], ids.Select(id => store.Read(id, Cancellation)!.Value.Content.ToArray()));
    }

    [Fact]
    public async Task Corrupted_external_base_is_refused()
    {
        var builder = new PackBuilder();
        var id = ObjectHeader.ComputeId(GitObjectType.Blob, "1234"u8, Sha1);
        builder.AddDelta(id, PackBuilder.CreateAppendingDelta(4, "x"u8));
        var pack = builder.Build();

        await ReadAsync(pack, findExternal: (_, _) => ValueTask.FromResult<PackObject?>(new(GitObjectType.Blob, "1234"u8.ToArray())));
        foreach (var wrong in new[] { new PackObject(GitObjectType.Blob, "abcd"u8.ToArray()), new PackObject(GitObjectType.Tree, "1234"u8.ToArray()) })
        {
            var error = await Assert.ThrowsAsync<GitInvalidDataException>(
                () => ReadAsync(pack, findExternal: (_, _) => ValueTask.FromResult<PackObject?>(wrong)));
            Assert.Contains("corrupted", error.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Cycles_and_missing_bases_are_refused()
    {
        var a = ObjectId.Parse(new string('a', 40));
        var b = ObjectId.Parse(new string('b', 40));
        var builder = new PackBuilder();
        var first = builder.AddDelta(a, PackBuilder.CreateAppendingDelta(1, "x"u8));
        var second = builder.AddDelta(b, PackBuilder.CreateAppendingDelta(1, "x"u8));

        await AssertRefusedAsync(builder.Build(), "missing");

        // With a wrong index, reading an object must not loop.
        var storage = new MemoryPackStorage();
        storage.Append(builder.Build());
        using var reader = new PackReader(storage, Sha1, id => id == a ? second : first, PackLimits.Default);
        Assert.Throws<GitInvalidDataException>(() => reader.Read(first, Cancellation));
    }

    [Fact]
    public async Task Duplicates_do_not_multiply_the_work()
    {
        // At each level, two identical objects, and two deltas by ID on them: applied naively, 2^40 deltas.
        var builder = new PackBuilder();
        var content = "0"u8.ToArray();
        builder.Add(GitObjectType.Blob, content);
        builder.Add(GitObjectType.Blob, content);
        for (var i = 0; i < 40; i++)
        {
            var id = ObjectHeader.ComputeId(GitObjectType.Blob, content, Sha1);
            var delta = PackBuilder.CreateAppendingDelta(content.Length, "x"u8);
            builder.AddDelta(id, delta);
            builder.AddDelta(id, delta);
            content = [.. content, (byte)'x'];
        }

        Assert.Equal(82, (await ReadAsync(builder.Build())).Entries.Count);
    }

    [Fact]
    public async Task Bombs_are_stopped_by_the_limits()
    {
        var limits = new PackLimits(MaxContentLength: 1_000_000, MaxHeldLength: 1_500_000, MaxTotalLength: 5_000_000);

        // An object that is only checked is not held in memory: it can exceed the first limit.
        var builder = new PackBuilder();
        var large = builder.Add(GitObjectType.Blob, new byte[2_000_000]);
        await ReadAsync(builder.Build(), limits: limits);
        builder.AddDelta(large, PackBuilder.CreateAppendingDelta(2_000_000, "x"u8));
        await AssertRefusedAsync(builder.Build(), "limit of 1000000", limits);

        // Seven bytes of delta are enough to copy 16 MB.
        builder = new PackBuilder();
        var position = builder.Add(GitObjectType.Blob, new byte[900_000]);
        List<byte> delta = [];
        PackBuilder.WriteLength(delta, 900_000);
        PackBuilder.WriteLength(delta, 900_000_000_000);
        for (var i = 0; i < 1_000_000; i++)
        {
            delta.AddRange([0xF0, 0xA0, 0xBB, 0x0D]);
        }

        builder.AddDelta(position, [.. delta]);
        await AssertRefusedAsync(builder.Build(), "limit", limits with { MaxContentLength = 10_000_000, MaxTotalLength = long.MaxValue });

        builder = new PackBuilder();
        position = builder.Add(GitObjectType.Blob, new byte[900_000]);
        for (var i = 0; i < 6; i++)
        {
            builder.AddDelta(position, PackBuilder.CreateAppendingDelta(900_000, [(byte)i]));
        }

        await AssertRefusedAsync(builder.Build(), "limit of 5000000", limits);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(4L)]
    [InlineData(6L)]
    [InlineData(long.MaxValue)]
    public async Task Wrong_announced_size_is_refused_without_reserving_memory(long length)
    {
        var builder = new PackBuilder();
        builder.Add(GitObjectType.Blob, "12345"u8, length);

        await AssertRefusedAsync(builder.Build(), "corrupted", PackLimits.Default);

        var storage = new MemoryPackStorage();
        storage.Append(builder.Build());
        using var reader = CreateReader(storage, Sha1, []);
        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<GitInvalidDataException>(() => reader.Read(PackIndexer.HeaderLength, Cancellation));
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 1_000_000);
    }

    [Theory]
    [InlineData("0501")] // Another size of base.
    [InlineData("04018001")] // Too long a copy.
    [InlineData("0402910402")] // A copy that starts at the end of the base.
    [InlineData("040100")] // Reserved instruction.
    [InlineData("040103616263")] // Another size of result.
    [InlineData("0403036162")] // Truncated insertion.
    [InlineData("040490")] // Truncated copy.
    [InlineData("04")]
    [InlineData("")]
    [InlineData("80")]
    [InlineData("04FFFFFFFFFFFFFFFFFFFF7F")]
    public async Task Malformed_deltas_are_refused(string delta)
    {
        var builder = new PackBuilder();
        var position = builder.Add(GitObjectType.Blob, "1234"u8);
        builder.AddDelta(position, Convert.FromHexString(delta));

        await Assert.ThrowsAsync<GitInvalidDataException>(() => ReadAsync(builder.Build()));
    }

    [Fact]
    public async Task Invalid_packs_are_refused()
    {
        var builder = new PackBuilder();
        var first = builder.Add(GitObjectType.Blob, "1234"u8);
        builder.AddDelta(first, PackBuilder.CreateAppendingDelta(4, "x"u8));
        var pack = builder.Build();
        await ReadAsync(pack);

        for (var length = 0; length < pack.Length; length++)
        {
            await Assert.ThrowsAsync<GitInvalidDataException>(() => ReadAsync(pack[..length]));
        }

        for (var position = pack.Length - 20; position < pack.Length; position++)
        {
            var altered = pack.ToArray();
            altered[position] ^= 1;
            await AssertRefusedAsync(altered, "checksum");
        }

        builder.Count = 1;
        await Assert.ThrowsAsync<GitInvalidDataException>(() => ReadAsync(builder.Build()));
        builder.Count = uint.MaxValue;
        await Assert.ThrowsAsync<GitInvalidDataException>(() => ReadAsync(builder.Build()));

        // A base that is not the start of an object, or that is outside of the pack.
        foreach (var offset in new[] { first + 1, first - 1, 0, -1000 })
        {
            builder = new PackBuilder();
            builder.Add(GitObjectType.Blob, "1234"u8);
            builder.AddDelta(offset, PackBuilder.CreateAppendingDelta(4, "x"u8));
            await Assert.ThrowsAsync<GitInvalidDataException>(() => ReadAsync(builder.Build()));
        }
    }

    [Fact]
    public async Task No_mutation_causes_a_crash_or_a_loop()
    {
        using var repository = CreateHistory(Sha1, versions: 6);
        var original = CreatePack(repository, "main\nv1", ["--delta-base-offset"])[..^20];
        var random = new Random(1);
        var limits = new PackLimits(10_000_000, 50_000_000, 100_000_000);
        var watch = Stopwatch.StartNew();
        for (var i = 0; i < 3000; i++)
        {
            var pack = original.ToArray();
            for (var count = random.Next(1, 4); count > 0; count--)
            {
                pack[random.Next(8, pack.Length)] = (byte)random.Next(256);
            }

            pack = PackBuilder.AddChecksum(pack);
            try
            {
                await ReadAsync(pack, limits: limits);
            }
            catch (GitInvalidDataException)
            {
                // Expected: any other exception fails the test.
            }

            var storage = new MemoryPackStorage();
            storage.Append(pack);
            using var reader = new PackReader(storage, Sha1, _ => random.Next(pack.Length), limits);
            try
            {
                reader.Read(random.Next(12, pack.Length), Cancellation);
            }
            catch (GitInvalidDataException)
            {
                // Same here.
            }
        }

        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 60);
    }

    [Fact]
    public async Task No_mutation_of_a_delta_causes_a_crash()
    {
        // Compressed data protect deltas by a checksum: they must be altered before the compression.
        var content = Encoding.ASCII.GetBytes(string.Join('\n', Enumerable.Range(0, 200)));
        byte[] original = [.. PackBuilder.CreateAppendingDelta(content.Length, "added"u8)];
        var random = new Random(1);
        var accepted = 0;
        for (var i = 0; i < 20_000; i++)
        {
            var delta = original.ToList();
            for (var count = random.Next(1, 4); count > 0; count--)
            {
                var position = random.Next(delta.Count);
                if (random.Next(3) == 0)
                {
                    delta.RemoveAt(position);
                }
                else
                {
                    delta[position] = (byte)random.Next(256);
                }
            }

            var builder = new PackBuilder();
            builder.AddDelta(builder.Add(GitObjectType.Blob, content), [.. delta]);
            try
            {
                await ReadAsync(builder.Build(), limits: new PackLimits(10_000_000, 50_000_000, 100_000_000));
                accepted++;
            }
            catch (GitInvalidDataException)
            {
                // Expected: any other exception fails the test.
            }
        }

        Assert.InRange(accepted, 100, 19_900);
    }

    [Fact]
    public void Storage_in_memory_behaves_like_a_file()
    {
        var random = new Random(1);
        var storage = new MemoryPackStorage();
        var expected = new List<byte>();
        for (var i = 0; i < 200; i++)
        {
            var data = new byte[random.Next(20_000)];
            random.NextBytes(data);
            storage.Append(data);
            expected.AddRange(data);
            if (i % 20 == 19)
            {
                var length = random.Next(expected.Count);
                storage.Truncate(length);
                expected.RemoveRange(length, expected.Count - length);
            }

            var position = random.Next(Math.Max(1, expected.Count - 5));
            var overwritten = data.AsSpan(0, Math.Min(data.Length, expected.Count - position)).ToArray();
            Array.Reverse(overwritten);
            storage.Overwrite(position, overwritten);
            expected.RemoveRange(position, overwritten.Length);
            expected.InsertRange(position, overwritten);
        }

        Assert.Equal(expected, GetBytes(storage));
        Assert.Equal(0, storage.Read(storage.Length, new byte[1]));
        Assert.Equal(0, storage.Read(storage.Length + 1_000_000, new byte[1]));
    }

    private static TestRepository CreateHistory(GitHashAlgorithm algorithm, int versions = 40)
    {
        var repository = new TestRepository(algorithm);
        var random = new Random(1);
        var lines = Enumerable.Range(0, 400).Select(i => $"line {i} {random.Next()}").ToList();
        var stream = new StringBuilder("blob\nmark :1\ndata 0\n\n");
        for (var i = 0; i < versions; i++)
        {
            lines[random.Next(lines.Count)] = $"changed {i}";
            lines.Insert(random.Next(lines.Count), $"added {i}");
            var content = string.Join('\n', lines);
            stream.Append(CultureInfo.InvariantCulture, $"commit refs/heads/main\ncommitter A <a@x> {1_700_000_000 + i} +0000\ndata 2\nm\n");
            stream.Append(CultureInfo.InvariantCulture, $"M 100644 inline dir/file\ndata {content.Length}\n{content}\n");
            stream.Append(CultureInfo.InvariantCulture, $"M 100644 inline dir/other{i}\ndata {content.Length / 2}\n{content[..(content.Length / 2)]}\n");
        }

        stream.Append("tag v1\nfrom refs/heads/main\ntagger A <a@x> 1700000000 +0000\ndata 2\nt\n");
        repository.GitWithInput(Encoding.ASCII.GetBytes(stream.ToString()), "fast-import", "--quiet");
        repository.Git("symbolic-ref", "HEAD", "refs/heads/main");
        return repository;
    }

    private static byte[] CreatePack(TestRepository repository, string revisions, string[] options) =>
        repository.Run(
            Encoding.ASCII.GetBytes(revisions + "\n"),
            ["pack-objects", "--stdout", "--revs", "--no-reuse-delta", "--window=20", "--depth=50", "-q", .. options]);

    private static async Task<(IReadOnlyList<PackEntry> Entries, ObjectId Checksum, MemoryPackStorage Storage)> ReadAsync(
        byte[] pack, GitHashAlgorithm algorithm = Sha1, ExternalObjectReader? findExternal = null, PackLimits? limits = null)
    {
        var storage = new MemoryPackStorage();
        var (entries, checksum) = await PackIndexer.ReadAsync(
            PipeReader.Create(new ReadOnlySequence<byte>(pack)), storage, algorithm, findExternal, limits ?? PackLimits.Default, Cancellation);
        return (entries, checksum, storage);
    }

    private static async Task AssertRefusedAsync(byte[] pack, string reason, PackLimits? limits = null)
    {
        var error = await Assert.ThrowsAsync<GitInvalidDataException>(() => ReadAsync(pack, limits: limits));
        Assert.Contains(reason, error.Message, StringComparison.Ordinal);
    }

    private static PackReader CreateReader(IPackStorage storage, GitHashAlgorithm algorithm, IReadOnlyList<PackEntry> entries)
    {
        var offsets = entries.DistinctBy(e => e.Id).ToDictionary(e => e.Id, e => e.Offset);
        return new PackReader(storage, algorithm, id => offsets.TryGetValue(id, out var offset) ? offset : null, PackLimits.Default);
    }

    private static byte[] GetBytes(MemoryPackStorage storage)
    {
        var bytes = new byte[storage.Length + 1];
        Assert.Equal(storage.Length, storage.Read(0, bytes));
        return bytes[..^1];
    }

    private static ReadOnlySequence<byte> CreateSequence(byte[] data, int size)
    {
        var first = new Segment(data.AsMemory(0, Math.Min(size, data.Length)), 0);
        var last = first;
        for (var offset = size; offset < data.Length; offset += size)
        {
            last = last.Append(data.AsMemory(offset, Math.Min(size, data.Length - offset)));
        }

        return new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);
    }

    private sealed class Segment : ReadOnlySequenceSegment<byte>
    {
        public Segment(ReadOnlyMemory<byte> memory, long index)
        {
            Memory = memory;
            RunningIndex = index;
        }

        public Segment Append(ReadOnlyMemory<byte> memory)
        {
            var next = new Segment(memory, RunningIndex + Memory.Length);
            Next = next;
            return next;
        }
    }
}
