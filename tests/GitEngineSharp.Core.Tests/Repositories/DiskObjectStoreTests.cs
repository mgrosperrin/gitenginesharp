using System.Diagnostics;
using System.Globalization;
using System.IO.Pipelines;
using System.Text;
using GitEngineSharp.Configuration;
using GitEngineSharp.Files;
using GitEngineSharp.Objects;
using GitEngineSharp.Packs;
using GitEngineSharp.Repositories;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.Repositories;

public sealed class DiskObjectStoreTests : IDisposable
{
    private readonly TestRepository _git = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string GitDirectory => Path.Join(_git.Path, ".git");

    private string PackDirectory => Path.Join(GitDirectory, "objects", "pack");

    public void Dispose() => _git.Dispose();

    [Theory]
    [InlineData(GitHashAlgorithm.Sha1, "2")]
    [InlineData(GitHashAlgorithm.Sha256, "2")]
    [InlineData(GitHashAlgorithm.Sha1, "1")]
    public void Packs_of_Git_are_read(GitHashAlgorithm algorithm, string indexVersion)
    {
        using var git = new TestRepository(algorithm);
        AddHistory(git, 40);
        git.Git("-c", $"pack.indexVersion={indexVersion}", "gc", "-q");
        AddHistory(git, 5);
        CheckAll(git, algorithm);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Multi_pack_index_is_used_with_other_packs_and_loose_objects(bool isUsed)
    {
        for (var i = 0; i < 3; i++)
        {
            AddHistory(_git, 5);
            _git.Git("repack", "-q");
        }

        _git.Git("multi-pack-index", "write");
        AddHistory(_git, 5);
        _git.Git("repack", "-q");
        AddHistory(_git, 5);
        _git.Git("config", "core.multiPackIndex", isUsed ? "true" : "false");
        CheckAll(_git, GitHashAlgorithm.Sha1);

        // Without the index of the packs, the common index is not enough, neither for Git nor here. If it is damaged, the others are used.
        var path = Path.Join(PackDirectory, "multi-pack-index");
        File.SetAttributes(path, FileAttributes.Normal);
        File.WriteAllBytes(path, File.ReadAllBytes(path)[..2000]);
        CheckAll(_git, GitHashAlgorithm.Sha1);
    }

    [Fact]
    public void Multi_pack_index_finds_the_pack_of_each_object()
    {
        for (var i = 0; i < 3; i++)
        {
            AddHistory(_git, 5);
            _git.Git("repack", "-q");
        }

        _git.Git("multi-pack-index", "write");
        using var index = new MultiPackIndex(Path.Join(PackDirectory, "multi-pack-index"), GitHashAlgorithm.Sha1);
        Assert.Equal(3, index.PackNames.Count);
        foreach (var name in index.PackNames)
        {
            using var pack = new PackIndex(Path.Join(PackDirectory, name + ".idx"), GitHashAlgorithm.Sha1);
            Assert.Contains(ListObjects(_git).Select(o => o.Id), id => index.FindPack(id) == name && pack.FindOffset(id) is not null);
        }

        Assert.All(ListObjects(_git), o => Assert.NotNull(index.FindPack(o.Id)));
        Assert.Null(index.FindPack(ObjectId.Parse(new string('1', 40))));
    }

    [Theory]
    [InlineData(GitHashAlgorithm.Sha1, false)]
    [InlineData(GitHashAlgorithm.Sha256, false)]
    [InlineData(GitHashAlgorithm.Sha1, true)]
    public async Task Received_pack_is_the_same_as_with_Git(GitHashAlgorithm algorithm, bool isShared)
    {
        using var git = new TestRepository(algorithm);
        AddHistory(git, 40);
        var pack = git.Run(Encoding.ASCII.GetBytes("HEAD\n"), "pack-objects", "--revs", "--stdout", "-q", "--delta-base-offset");
        using var target = new TestRepository(algorithm);
        using var reference = new TestRepository(algorithm);
        foreach (var repository in new[] { target, reference })
        {
            repository.Git("config", "pack.writeReverseIndex", "true");
            if (isShared)
            {
                repository.Git("config", "core.sharedRepository", "group");
            }
        }

        reference.Run(pack, "index-pack", "--stdin", "--rev-index");
        var tip = ObjectId.Parse(git.Git("rev-parse", "HEAD"));
        using (var store = Open(target, algorithm))
        {
            using var received = await store.ReceiveAsync(PipeReader.Create(new MemoryStream(pack)), Token);
            Assert.Equal(GitObjectType.Commit, received.Content.Entries[tip].Type);
            Assert.Null(store.FindType(tip));
            store.Add(received);
            Assert.Equal(GitObjectType.Commit, store.FindType(tip));
        }

        var expected = ListPacks(reference);
        Assert.Equal([".idx", ".pack", ".rev"], expected.Select(f => f.Extension).Order());
        Assert.Equal(expected.Select(f => f.Name), ListPacks(target).Select(f => f.Name));
        foreach (var (theirs, ours) in expected.Zip(ListPacks(target)))
        {
            Assert.Equal(File.ReadAllBytes(theirs.FullName), File.ReadAllBytes(ours.FullName));
            Assert.Equal(theirs.IsReadOnly, ours.IsReadOnly);
            if (!OperatingSystem.IsWindows())
            {
                Assert.Equal(theirs.UnixFileMode, ours.UnixFileMode);
            }
        }

        target.Git("verify-pack", expected.Single(f => f.Extension == ".idx").FullName);
        target.Git("update-ref", "refs/heads/main", tip.ToString());
        Assert.Equal("", target.Git("fsck", "--strict", "--full", "--no-dangling"));
        CheckAll(target, algorithm);
    }

    [Fact]
    public async Task Thin_pack_is_completed_with_objects_of_the_disk()
    {
        AddHistory(_git, 20);
        using var target = new TestRepository();
        var known = _git.Git("rev-parse", "HEAD~5");
        target.Run(_git.Run(Encoding.ASCII.GetBytes(known + "\n"), "pack-objects", "--revs", "--stdout", "-q"), "unpack-objects", "-q");
        var thin = _git.Run(Encoding.ASCII.GetBytes($"HEAD\n^{known}\n"), "pack-objects", "--revs", "--stdout", "-q", "--thin");

        using (var store = Open(target))
        {
            using var received = await store.ReceiveAsync(PipeReader.Create(new MemoryStream(thin)), Token);
            store.Add(received);
        }

        target.Git("verify-pack", ListPacks(target).Single(f => f.Extension == ".idx").FullName);
        target.Git("update-ref", "refs/heads/main", _git.Git("rev-parse", "HEAD"));
        Assert.Equal("", target.Git("fsck", "--strict", "--full", "--no-dangling"));
    }

    [Fact]
    public async Task Refused_or_unused_pack_leaves_nothing()
    {
        AddHistory(_git, 5);
        var pack = _git.Run(Encoding.ASCII.GetBytes("HEAD\n"), "pack-objects", "--revs", "--stdout", "-q");
        using var target = new TestRepository();
        using var store = Open(target);
        (await store.ReceiveAsync(PipeReader.Create(new MemoryStream(pack)), Token)).Dispose();
        await Assert.ThrowsAsync<GitInvalidDataException>(
            async () => await store.ReceiveAsync(PipeReader.Create(new MemoryStream(pack[..^30])), Token));
        Assert.Empty(Directory.GetFiles(Path.Join(target.Path, ".git", "objects"), "*", SearchOption.AllDirectories));

        // The same pack twice, which changes nothing.
        for (var i = 0; i < 2; i++)
        {
            using var received = await store.ReceiveAsync(PipeReader.Create(new MemoryStream(pack)), Token);
            store.Add(received);
        }

        Assert.Equal(3, ListPacks(target).Count);
    }

    [Fact]
    public void Objects_are_borrowed_from_other_repositories()
    {
        AddHistory(_git, 10);
        _git.Git("gc", "-q");
        AddHistory(_git, 3);
        _git.Git("clone", "-q", "--shared", "--no-checkout", _git.Path, "../second");
        var second = Path.Join(_git.Root, "second");
        var name = OperatingSystem.IsWindows() ? "thïrd" : "\"thïrd\"\t\n";
        _git.Git("clone", "-q", "--shared", "--no-checkout", second, "../" + name);
        _git.Git("init", "-q", "../fourth");
        var quoted = name.Replace("\"", "\\\"", StringComparison.Ordinal).Replace("\t", "\\t", StringComparison.Ordinal)
            .Replace("\n", "\\012", StringComparison.Ordinal).Replace("ï", "\\303\\257", StringComparison.Ordinal);
        var fourth = Path.Join(_git.Root, "fourth");
        File.WriteAllText(Path.Join(fourth, ".git", "objects", "info", "alternates"), $"\"../../../{quoted}/.git/objects\"\n");
        Assert.Equal("commit", _git.Git("-C", fourth, "cat-file", "-t", _git.Git("rev-parse", "HEAD")));

        // A loop, a directory that does not exist, a comment, and a relative path.
        File.AppendAllText(Path.Join(GitDirectory, "objects", "info", "alternates"), $"# comment\n/none\n\n{new string('a', 10_000)}\n../../../second/.git/objects\n");
        using var store = Open(Path.Join(fourth, ".git"));
        foreach (var (id, type) in ListObjects(_git))
        {
            Assert.Equal(type, store.FindType(id));
        }
    }

    [Fact]
    public async Task Objects_are_found_while_Git_moves_them()
    {
        AddHistory(_git, 30);
        using var store = Open(_git);
        var objects = ListObjects(_git);
        var repacking = Task.Run(
            () =>
            {
                for (var i = 0; i < 8; i++)
                {
                    _git.Git("commit", "-q", "--allow-empty", "-m", $"empty {i}");
                    _git.Git("repack", "-q", "-a", "-d", "--no-write-bitmap-index");
                    _git.Git("prune-packed", "-q");
                }
            },
            Token);
        do
        {
            foreach (var (id, type) in objects)
            {
                Assert.Equal(type, store.Read(id, Token)?.Type);
                using var other = Open(_git);
                Assert.Equal(type, other.FindType(id));
            }
        }
        while (!repacking.IsCompleted);

        await repacking;
    }

    [Fact]
    public async Task Threads_that_miss_the_same_change_find_objects()
    {
        using var source = new TestRepository();
        for (var i = 0; i < 20; i++)
        {
            AddHistory(source, 2);
            using var store = Open(_git);
            Assert.Null(store.FindType(ObjectId.Parse(new string('1', 40))));
            _git.Run(source.Run("HEAD\n"u8, "pack-objects", "--revs", "--stdout", "-q"), "index-pack", "--stdin");
            var tip = ObjectId.Parse(source.Git("rev-parse", "HEAD"));
            using var barrier = new Barrier(8);
            var types = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Factory.StartNew(
                () =>
                {
                    barrier.SignalAndWait(Token);
                    return store.FindType(tip);
                },
                Token,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default)));
            Assert.All(types, type => Assert.Equal(GitObjectType.Commit, type));
        }
    }

    [Fact]
    public void Closed_store_opens_nothing()
    {
        AddHistory(_git, 3);
        _git.Git("gc", "-q");
        var store = Open(_git);
        var tip = ObjectId.Parse(_git.Git("rev-parse", "HEAD"));
        Assert.NotNull(store.FindType(tip));
        store.Dispose();
        Assert.Throws<ObjectDisposedException>(() => store.FindType(tip));
    }

    [Fact]
    public void Hostile_offset_does_not_hide_another_copy()
    {
        AddHistory(_git, 3);
        _git.Git("repack", "-q");
        var index = ListPacks(_git).Single(f => f.Extension == ".idx").FullName;
        var tip = ObjectId.Parse(_git.Git("rev-parse", "HEAD"));
        ObjectId checksum;
        using (var original = new PackIndex(index, GitHashAlgorithm.Sha1))
        {
            checksum = original.PackChecksum;
        }

        File.SetAttributes(index, FileAttributes.Normal);
        var entries = ListObjects(_git).Select(o => new PackEntry(o.Id, long.MaxValue, 0, o.Type, 0)).ToList();
        entries[0] = entries[0] with { Offset = 12 };
        entries[1] = entries[1] with { Offset = 13 };
        using (var file = File.Create(index))
        {
            PackIndexWriter.WriteIndex(file, entries, checksum);
        }

        using var store = Open(_git);
        Assert.Equal(GitObjectType.Commit, store.Read(tip, Token)?.Type);
        foreach (var file in Directory.GetFiles(Path.Join(GitDirectory, "objects", tip.ToString()[..2])))
        {
            File.SetAttributes(file, FileAttributes.Normal);
            File.Delete(file);
        }

        Assert.Throws<GitInvalidDataException>(() => store.Read(tip, Token));
    }

    [Fact]
    public async Task Packed_object_is_not_written_again()
    {
        AddHistory(_git, 3);
        _git.Git("gc", "-q");
        var id = ObjectId.Parse(_git.Git("rev-parse", "HEAD:file.txt"));
        var pack = ListPacks(_git).Single(f => f.Extension == ".pack");
        pack.IsReadOnly = false;
        pack.LastWriteTimeUtc = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        using var store = Open(_git);
        await store.WriteAsync(ObjectSource.FromObject(GitBlob.Create(store.Read(id, Token)!.Value.Content.ToArray(), GitHashAlgorithm.Sha1)), Token);
        Assert.False(File.Exists(Path.Join(GitDirectory, "objects", id.ToString()[..2], id.ToString()[2..])));

        // "git gc" sees that the pack is still useful.
        pack.Refresh();
        Assert.True(pack.LastWriteTimeUtc > DateTime.UtcNow.AddMinutes(-5));

        var other = GitBlob.Create("other"u8.ToArray(), GitHashAlgorithm.Sha1);
        await store.WriteAsync(ObjectSource.FromObject(other), Token);
        Assert.Equal(GitObjectType.Blob, store.FindType(other.Id));
    }

    [Fact]
    public void Unusable_pack_does_not_make_objects_look_missing()
    {
        AddHistory(_git, 3);
        _git.Git("gc", "-q");
        var tip = ObjectId.Parse(_git.Git("rev-parse", "HEAD"));
        var index = ListPacks(_git).Single(f => f.Extension == ".idx").FullName;
        File.SetAttributes(index, FileAttributes.Normal);
        var original = File.ReadAllBytes(index);
        foreach (var data in new[] { original[..500], original[..^1], [.. original, 0], [.. original[..^30], .. new byte[30]], [] })
        {
            File.WriteAllBytes(index, data);
            using var store = Open(_git);
            Assert.Throws<GitInvalidDataException>(() => store.FindType(tip));
            Assert.Throws<GitInvalidDataException>(() => store.Read(tip, Token));
        }

        // An index without its pack says nothing.
        File.WriteAllBytes(index, original);
        var pack = Path.ChangeExtension(index, ".pack");
        File.Move(pack, pack + ".old");
        using (var store = Open(_git))
        {
            Assert.Null(store.FindType(tip));
        }
    }

    [Fact]
    public void Damaged_indexes_never_block_or_crash()
    {
        AddHistory(_git, 10);
        _git.Git("gc", "-q");
        _git.Git("multi-pack-index", "write");
        var objects = ListObjects(_git).Select(o => o.Id).ToList();
        var random = new Random(3);
        var watch = Stopwatch.StartNew();
        foreach (var path in new[] { ListPacks(_git).Single(f => f.Extension == ".idx").FullName, Path.Join(PackDirectory, "multi-pack-index") })
        {
            File.SetAttributes(path, FileAttributes.Normal);
            var original = File.ReadAllBytes(path);
            for (var i = 0; i < 300; i++)
            {
                var data = original.ToArray();
                for (var j = random.Next(1, 4); j > 0; j--)
                {
                    data[random.Next(random.Next(2) == 0 ? 100 : data.Length)] = (byte)random.Next(256);
                }

                File.WriteAllBytes(path, data);
                using var store = Open(_git);
                foreach (var id in objects.Take(20))
                {
                    try
                    {
                        store.Read(id, Token);
                    }
                    catch (GitInvalidDataException)
                    {
                    }
                }
            }

            File.WriteAllBytes(path, original);
        }

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(60));
    }

    [Fact]
    public void Large_offsets_are_written_and_read()
    {
        var random = new Random(4);
        var entries = Enumerable.Range(0, 1000).Select(i =>
        {
            var bytes = new byte[20];
            random.NextBytes(bytes);
            return new PackEntry(new ObjectId(bytes), i * 5_000_000L, (uint)i, GitObjectType.Blob, i);
        }).ToList();
        var path = Path.Join(_git.Root, "large.idx");
        var checksum = ObjectId.Parse(new string('2', 40));
        using (var file = File.Create(path))
        {
            PackIndexWriter.WriteIndex(file, entries, checksum);
        }

        using var index = new PackIndex(path, GitHashAlgorithm.Sha1);
        Assert.Equal((1000, checksum), (index.Count, index.PackChecksum));
        Assert.All(entries, e => Assert.Equal(e.Offset, index.FindOffset(e.Id)));
        Assert.Equal(
            entries.Select(e => $"{e.Offset} {e.Id} ({e.Crc:x8})").Order(),
            _git.GitWithInput(File.ReadAllBytes(path), "show-index").Split('\n').Order());
    }

    [Fact]
    public void Shallow_commits_are_those_of_the_file()
    {
        AddHistory(_git, 10);
        _git.Git("clone", "-q", "--depth=3", "--no-checkout", "file://" + _git.Path.Replace('\\', '/'), "../shallow");
        using var store = Open(Path.Join(_git.Root, "shallow", ".git"));
        Assert.Equal([ObjectId.Parse(_git.Git("rev-parse", "HEAD~2"))], store.Shallow);
        using var repository = new GitRepository(store);
        Assert.True(repository.IsShallow);
        Assert.Throws<GitTruncatedHistoryException>(
            () => repository.GetHistory(ObjectId.Parse(_git.Git("rev-parse", "HEAD")), cancellationToken: Token).Count());

        _git.Git("-C", "../shallow", "fetch", "-q", "--unshallow");
        Assert.Empty(store.Shallow);
        Assert.Equal(10, repository.GetHistory(ObjectId.Parse(_git.Git("rev-parse", "HEAD")), cancellationToken: Token).Count());
    }

    private static void AddHistory(TestRepository git, int count)
    {
        var start = int.Parse(git.TryRun("rev-list", "--count", "HEAD") is (0, var output) ? output.Trim() : "0", CultureInfo.InvariantCulture);
        var stream = new StringBuilder();
        for (var i = start; i < start + count; i++)
        {
            var text = string.Concat(Enumerable.Range(0, 200).Select(n => $"line {(n == i * 7 % 200 ? i : 0)} {n}\n"));
            stream.Append(CultureInfo.InvariantCulture, $"commit refs/heads/main\ncommitter C <c@example.com> {1_700_000_000 + i} +0000\ndata 7\nchange\n");
            stream.Append(i == start && start > 0 ? "from refs/heads/main^0\n" : "");
            stream.Append(CultureInfo.InvariantCulture, $"M 100644 inline file.txt\ndata {text.Length}\n{text}\nM 100644 inline dir/{i}\ndata 1\n{i % 10}\n");
        }

        git.GitWithInput(Encoding.ASCII.GetBytes(stream.ToString()), "-c", "fastimport.unpackLimit=100000", "fast-import", "--quiet");
    }

    private static List<(ObjectId Id, GitObjectType Type)> ListObjects(TestRepository git) =>
        [.. git.Git("cat-file", "--batch-all-objects", "--batch-check=%(objectname) %(objecttype)").Split('\n').Select(line =>
            (ObjectId.Parse(line.Split(' ')[0]), Enum.Parse<GitObjectType>(line.Split(' ')[1], ignoreCase: true)))];

    private static List<FileInfo> ListPacks(TestRepository git) =>
        [.. new DirectoryInfo(Path.Join(git.Path, ".git", "objects", "pack")).GetFiles().OrderBy(f => f.Name, StringComparer.Ordinal)];

    /// <summary>Reads all the objects, and compares them with what Git says.</summary>
    private static void CheckAll(TestRepository git, GitHashAlgorithm algorithm)
    {
        using var store = Open(git, algorithm);
        var objects = ListObjects(git);
        Assert.NotEmpty(objects);
        foreach (var (id, type) in objects)
        {
            Assert.Equal(type, store.FindType(id));
            var value = store.Read(id, Token)!.Value;
            Assert.Equal(type, value.Type);
            Assert.Equal(value.Content.Length, store.FindLength(id));
            Assert.Equal(id, ObjectHeader.ComputeId(type, value.Content.Span, algorithm));
        }

        Assert.Null(store.FindType(ObjectId.Parse(new string('1', objects[0].Id.ToString().Length))));
        Assert.Null(store.FindLength(ObjectId.Parse(new string('1', objects[0].Id.ToString().Length))));
    }

    private static DiskObjectStore Open(TestRepository git, GitHashAlgorithm algorithm = GitHashAlgorithm.Sha1) =>
        Open(Path.Join(git.Path, ".git"), algorithm);

    private static DiskObjectStore Open(string directory, GitHashAlgorithm algorithm = GitHashAlgorithm.Sha1)
    {
        var configuration = new GitConfiguration(new ConfigurationSources { GitDirectory = directory, CommonDirectory = directory });
        return new DiskObjectStore(directory, algorithm, DiskObjectOptions.Read(configuration), PackLimits.Default);
    }
}
