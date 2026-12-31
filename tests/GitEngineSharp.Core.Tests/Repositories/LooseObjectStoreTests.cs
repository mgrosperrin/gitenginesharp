using System.IO.Compression;
using System.Text;
using GitEngineSharp.Configuration;
using GitEngineSharp.Files;
using GitEngineSharp.Objects;
using GitEngineSharp.Repositories;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.Repositories;

public sealed class LooseObjectStoreTests : IDisposable
{
    private const long MaxLength = 10_000_000;

    private readonly TestRepository _git = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string ObjectsDirectory => Path.Join(_git.Path, ".git", "objects");

    public void Dispose() => _git.Dispose();

    [Theory]
    [InlineData(GitHashAlgorithm.Sha1)]
    [InlineData(GitHashAlgorithm.Sha256)]
    public async Task Written_objects_are_read_by_Git(GitHashAlgorithm algorithm)
    {
        using var git = new TestRepository(algorithm);
        var store = new LooseObjectStore(Path.Join(git.Path, ".git", "objects"), algorithm) { Options = new LooseObjectOptions() };
        var random = new Random(1);
        foreach (var length in new[] { 0, 1, 1000, 32 * 1024, 200_000 })
        {
            var content = new byte[length];
            random.NextBytes(content);
            var blob = GitBlob.Create(content, algorithm);
            var tree = Encoding.ASCII.GetBytes("100644 file\0").Concat(Convert.FromHexString(blob.Id.ToString())).ToArray();
            var treeId = ObjectHeader.ComputeId(GitObjectType.Tree, tree, algorithm);

            await store.WriteAsync(ObjectSource.FromObject(blob), Token);
            await store.WriteAsync(ObjectSource.FromObject(GitTree.Parse(tree, algorithm)), Token);

            Assert.Equal(content, git.Run([], "cat-file", "blob", blob.Id.ToString()));
            Assert.Equal(content, store.Read(blob.Id, MaxLength, Token)!.Value.Content.ToArray());
            Assert.Equal((GitObjectType.Blob, length), store.ReadHeader(blob.Id));
            Assert.Equal($"100644 blob {blob.Id}\tfile", git.Git("ls-tree", treeId.ToString()));
        }

        Assert.Equal("", git.Git("fsck", "--strict", "--full", "--no-dangling"));
    }

    [Fact]
    public async Task Stream_is_written_without_being_held()
    {
        var content = Enumerable.Range(0, 300_000).Select(i => (byte)(i * 7 / 3)).ToArray();
        var id = ObjectHeader.ComputeId(GitObjectType.Blob, content, GitHashAlgorithm.Sha1);
        await CreateStore().WriteAsync(FromStream(id, content.Length, content), Token);
        Assert.Equal(content, _git.Run([], "cat-file", "blob", id.ToString()));
    }

    [Fact]
    public async Task Changed_content_leaves_nothing()
    {
        var content = "content"u8.ToArray();
        var id = ObjectHeader.ComputeId(GitObjectType.Blob, content, GitHashAlgorithm.Sha1);
        foreach (var changed in new[] { "Content", "conten", "content+" })
        {
            await Assert.ThrowsAsync<IOException>(
                async () => await CreateStore().WriteAsync(FromStream(id, content.Length, Encoding.ASCII.GetBytes(changed)), Token));
        }

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await CreateStore().WriteAsync(
            ObjectSource.FromStream(id, content.Length, _ => throw new InvalidOperationException()), Token));
        Assert.Empty(Directory.GetFiles(ObjectsDirectory, "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("9")]
    [InlineData("-1")]
    public void Objects_of_Git_are_read(string level)
    {
        var content = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Range(0, 50_000)));
        var id = ObjectId.Parse(_git.GitWithInput(content, "-c", $"core.looseCompression={level}", "hash-object", "-w", "--stdin"));
        var store = CreateStore();

        Assert.True(store.Contains(id));
        Assert.Equal((GitObjectType.Blob, content.Length), store.ReadHeader(id));
        var value = store.Read(id, MaxLength, Token)!.Value;
        Assert.Equal(GitObjectType.Blob, value.Type);
        Assert.Equal(content, value.Content.ToArray());
        Assert.Throws<GitInvalidDataException>(() => store.Read(id, content.Length - 1, Token));
    }

    [Fact]
    public void Missing_object_gives_null()
    {
        var store = CreateStore();
        var id = ObjectId.Parse(new string('1', 40));
        Assert.False(store.Contains(id));
        Assert.Null(store.ReadHeader(id));
        Assert.Null(store.Read(id, MaxLength, Token));
        Assert.False(store.Refresh(id));
    }

    [Theory]
    [InlineData("")]
    [InlineData("blob")]
    [InlineData("blob 3")]
    [InlineData("blob \0")]
    [InlineData("blob 03\0abc")]
    [InlineData("blob -3\0abc")]
    [InlineData("blob +3\0abc")]
    [InlineData("blob 3 \0abc")]
    [InlineData("blob  3\0abc")]
    [InlineData("Blob 3\0abc")]
    [InlineData("none 3\0abc")]
    [InlineData("3\0abc")]
    [InlineData("blob 99999999999999999999\0abc")]
    [InlineData("commit 1111111111111111111111111111111111111\0")]
    public void Malformed_header_is_refused(string text)
    {
        var id = WriteFile(Compress(Encoding.ASCII.GetBytes(text)));
        Assert.Throws<GitInvalidDataException>(() => CreateStore().ReadHeader(id));
        Assert.Throws<GitInvalidDataException>(() => CreateStore().Read(id, MaxLength, Token));
    }

    [Theory]
    [InlineData("blob 4\0abc")]
    [InlineData("blob 2\0abc")]
    [InlineData("blob 9000000\0abc")]
    public void Wrong_size_is_refused(string text)
    {
        var id = WriteFile(Compress(Encoding.ASCII.GetBytes(text)));
        Assert.Throws<GitInvalidDataException>(() => CreateStore().Read(id, MaxLength, Token));
    }

    [Fact]
    public void Damaged_files_are_refused()
    {
        var content = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Range(0, 500)));
        var original = Compress([.. Encoding.ASCII.GetBytes($"blob {content.Length}\0"), .. content]);
        var random = new Random(2);
        for (var i = 0; i < 2000; i++)
        {
            var data = original.ToArray();
            data = random.Next(3) switch
            {
                0 => data[..random.Next(data.Length)],
                1 => [.. data, (byte)random.Next(256)],
                _ => Damage(data),
            };
            var id = WriteFile(data);
            try
            {
                // A few changes cannot be seen by the weak checksum of the file, but they give another ID, which is checked later.
                Assert.Equal(content.Length, CreateStore().Read(id, MaxLength, Token)!.Value.Content.Length);
                Assert.Equal(original.Length, data.Length);
            }
            catch (GitInvalidDataException)
            {
            }
        }

        byte[] Damage(byte[] data)
        {
            data[random.Next(data.Length)] ^= (byte)(1 << random.Next(8));
            return data;
        }
    }

    [Fact]
    public async Task Concurrent_writes_of_the_same_objects_are_valid()
    {
        var blobs = Enumerable.Range(0, 200).Select(i => GitBlob.Create(Encoding.ASCII.GetBytes($"content {i}"), GitHashAlgorithm.Sha1)).ToList();
        var files = blobs.Select((b, i) =>
        {
            var path = Path.Join(_git.Root, $"file{i}");
            File.WriteAllBytes(path, b.Content.ToArray());
            return path;
        }).ToArray();
        var git = Task.Run(() => _git.Git(["hash-object", "-w", .. files]), Token);
        await Parallel.ForEachAsync(
            Enumerable.Repeat(blobs, 8).SelectMany(b => b), Token,
            async (blob, token) => await CreateStore().WriteAsync(ObjectSource.FromObject(blob), token));
        await git;

        Assert.Equal("", _git.Git("fsck", "--strict", "--full", "--no-dangling"));
        Assert.Equal(blobs.Count, Directory.GetFiles(ObjectsDirectory, "*", SearchOption.AllDirectories).Length);
    }

    [Theory]
    [InlineData("umask")]
    [InlineData("group")]
    public async Task Directories_can_be_deleted_at_the_same_time(string shared)
    {
        _git.Git("config", "core.sharedRepository", shared);
        var store = new LooseObjectStore(ObjectsDirectory, GitHashAlgorithm.Sha1) { Options = ReadOptions() };
        using var stop = new CancellationTokenSource();
        var cleaning = Task.Run(
            () =>
            {
                while (!stop.IsCancellationRequested)
                {
                    try
                    {
                        _git.Git("prune", "--expire=1.hour.ago");
                    }
                    catch (InvalidOperationException)
                    {
                        // Git sometimes fails because this test deletes an object that it has just listed.
                    }
                }
            },
            Token);
        try
        {
            for (var i = 0; i < 500; i++)
            {
                var blob = GitBlob.Create(Encoding.ASCII.GetBytes($"content {i}"), GitHashAlgorithm.Sha1);
                await store.WriteAsync(ObjectSource.FromObject(blob), Token);
                var path = GetPath(blob.Id);
                Assert.True(File.Exists(path));
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
            }
        }
        finally
        {
            await stop.CancelAsync();
            await cleaning;
        }
    }

    [Fact]
    public async Task Existing_object_is_kept_and_marked_as_useful()
    {
        var id = ObjectId.Parse(_git.GitWithInput("content"u8, "hash-object", "-w", "--stdin"));
        var path = GetPath(id);
        var content = File.ReadAllBytes(path);
        MakeOld(path);
        await CreateStore().WriteAsync(ObjectSource.FromObject(GitBlob.Create("content"u8.ToArray(), GitHashAlgorithm.Sha1)), Token);
        Assert.Equal(content, File.ReadAllBytes(path));

        _git.Git("prune", "--expire=1.hour.ago");
        Assert.True(File.Exists(path));
        MakeOld(path);
        _git.Git("prune", "--expire=1.hour.ago");
        Assert.False(File.Exists(path));

        static void MakeOld(string path)
        {
            var file = new FileInfo(path);
            var isReadOnly = file.IsReadOnly;
            file.IsReadOnly = false;
            file.LastWriteTimeUtc = DateTime.UtcNow.AddDays(-30);
            file.IsReadOnly = isReadOnly;
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("group")]
    [InlineData("0640")]
    public async Task Permissions_are_those_of_Git(string? shared)
    {
        if (shared is not null)
        {
            _git.Git("config", "core.sharedRepository", shared);
        }

        var options = ReadOptions();
        var store = new LooseObjectStore(ObjectsDirectory, GitHashAlgorithm.Sha1) { Options = options };
        var blob = GitBlob.Create("written by the library"u8.ToArray(), GitHashAlgorithm.Sha1);
        await store.WriteAsync(ObjectSource.FromObject(blob), Token);
        var other = ObjectId.Parse(_git.GitWithInput("written by Git"u8, "hash-object", "-w", "--stdin"));

        Assert.Equal(new FileInfo(GetPath(other)).IsReadOnly, new FileInfo(GetPath(blob.Id)).IsReadOnly);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(File.GetUnixFileMode(GetPath(other)), File.GetUnixFileMode(GetPath(blob.Id)));
            Assert.Equal(
                File.GetUnixFileMode(Path.GetDirectoryName(GetPath(other))!), File.GetUnixFileMode(Path.GetDirectoryName(GetPath(blob.Id))!));
        }
    }

    [Fact]
    public async Task Settings_are_read_from_the_configuration()
    {
        Assert.Equal(1, ReadOptions().CompressionLevel);
        _git.Git("config", "core.compression", "0");
        Assert.Equal(0, ReadOptions().CompressionLevel);

        // Without compression, the content is visible in the file.
        var blob = GitBlob.Create("visible content"u8.ToArray(), GitHashAlgorithm.Sha1);
        await new LooseObjectStore(ObjectsDirectory, GitHashAlgorithm.Sha1) { Options = ReadOptions() }.WriteAsync(ObjectSource.FromObject(blob), Token);
        Assert.True(File.ReadAllBytes(GetPath(blob.Id)).AsSpan().IndexOf("visible content"u8) > 0);

        _git.Git("config", "core.looseCompression", "9");
        Assert.Equal(9, ReadOptions().CompressionLevel);
        _git.Git("config", "core.looseCompression", "10");
        Assert.Throws<GitInvalidDataException>(ReadOptions);
    }

    [Theory]
    [InlineData(null, false, true, true, false, false)]
    [InlineData("all", true, true, true, true, true)]
    [InlineData("none", false, false, false, false, false)]
    [InlineData("committed", true, true, true, false, true)]
    [InlineData("added,-loose-object", true, true, true, true, true)]
    [InlineData("none,index", false, true, true, true, false)]
    [InlineData("index, none", false, false, false, true, false)]
    [InlineData("index, none,", false, true, true, true, false)]
    [InlineData(",index,, loose-object", true, true, true, true, false)]
    [InlineData("-,index", false, true, true, false, false)]
    [InlineData("obj,none", true, true, false, false, false)]
    [InlineData("-pack, unknown,", false, false, false, false, false)]
    public void Hardened_files_are_chosen_by_the_configuration(
        string? value, bool looseObjects, bool packs, bool indexes, bool index, bool references)
    {
        if (value is not null)
        {
            _git.Git("config", "core.fsync", value);
        }

        var settings = HardeningSettings.Read(ReadConfiguration());
        Assert.Equal(
            (looseObjects, packs, indexes, index, references),
            (settings.IncludesLooseObjects, settings.IncludesPacks, settings.IncludesPackIndexes, settings.IncludesIndex, settings.IncludesReferences));

        _git.Git("config", "core.fsyncObjectFiles", "true");
        Assert.True(HardeningSettings.Read(ReadConfiguration()).IncludesLooseObjects);
    }

    private static ObjectSource FromStream(ObjectId id, long length, byte[] content) =>
        ObjectSource.FromStream(id, length, _ => ValueTask.FromResult<Stream>(new MemoryStream(content)));

    private static byte[] Compress(byte[] data)
    {
        using var output = new MemoryStream();
        using (var stream = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            stream.Write(data);
        }

        return output.ToArray();
    }

    private GitConfiguration ReadConfiguration() =>
        new(new ConfigurationSources { GitDirectory = Path.Join(_git.Path, ".git"), CommonDirectory = Path.Join(_git.Path, ".git") });

    private LooseObjectOptions ReadOptions() => LooseObjectOptions.Read(ReadConfiguration());

    private LooseObjectStore CreateStore() => new(ObjectsDirectory, GitHashAlgorithm.Sha1) { Options = new LooseObjectOptions() };

    private string GetPath(ObjectId id) => Path.Join(ObjectsDirectory, id.ToString()[..2], id.ToString()[2..]);

    private ObjectId WriteFile(byte[] data)
    {
        var id = ObjectId.Parse(new string('a', 40));
        Directory.CreateDirectory(Path.GetDirectoryName(GetPath(id))!);
        File.WriteAllBytes(GetPath(id), data);
        return id;
    }
}
