using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using GitEngineSharp.Staging;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.Staging;

public sealed class IndexFormatTests
{
    private static readonly ObjectId Id = ObjectId.Parse("e69de29bb2d1d6434b8b29ae775ad8c2e48c5391");

    [Theory]
    [InlineData(GitHashAlgorithm.Sha1, 2, false)]
    [InlineData(GitHashAlgorithm.Sha1, 4, true)]
    [InlineData(GitHashAlgorithm.Sha256, 2, true)]
    [InlineData(GitHashAlgorithm.Sha256, 4, false)]
    public void Index_of_Git_is_rewritten_identically(GitHashAlgorithm algorithm, int version, bool skipsHash)
    {
        using var git = CreateRepository(algorithm);
        git.Git("config", "index.skipHash", skipsHash ? "true" : "false");
        git.Git("update-index", "--index-version", version.ToString(System.Globalization.CultureInfo.InvariantCulture), "--force-write-index");
        CheckIdentical();

        git.Git("write-tree");
        CheckIdentical();

        git.Git("update-index", "--assume-unchanged", "a/file");
        CheckIdentical();

        git.WriteFile("new", "");
        git.Git("add", "-N", "new");
        git.Git("update-index", "--skip-worktree", "b");
        var index = CheckIdentical();
        Assert.Equal(version == 2 ? 3 : 4, index.Version);
        Assert.True(index.Find("a/file")!.IsAssumedValid);
        Assert.True(index.Find("b")!.IsSkippedInWorkTree);
        Assert.True(index.Find("new")!.IsIntentToAdd);

        // A conflict, then its resolution.
        var id = git.Git("rev-parse", ":b");
        SetIndexInfo(git, $"0 {id}\tc\n100644 {id} 1\tc\n100755 {id} 3\tc\n");
        index = CheckIdentical();
        Assert.Null(index.Find("c"));
        Assert.Equal(GitFileMode.Executable, index.Find("c", 3)!.Mode);
        SetIndexInfo(git, $"100644 {id} 0\tc\n");
        index = CheckIdentical();
        Assert.Equal([1, 3], index.ResolveUndo!.GetEntries("c").Select(e => e.Stage));

        StagingIndex CheckIdentical()
        {
            var content = File.ReadAllBytes(git.GetIndexPath());
            var result = IndexSample.Parse(content, algorithm);
            Assert.Equal(content, IndexSample.Write(result, skipsHash: skipsHash));
            return result;
        }
    }

    [Fact]
    public void Ignored_extensions_are_dropped()
    {
        using var git = CreateRepository(GitHashAlgorithm.Sha1);
        git.Git("config", "index.threads", "2");
        git.Git("config", "index.recordOffsetTable", "true");
        git.Git("config", "index.recordEndOfIndexEntries", "true");
        git.Git("update-index", "--index-version", "4", "--force-untracked-cache");
        git.Git("status");
        var content = File.ReadAllBytes(git.GetIndexPath());
        var text = Encoding.Latin1.GetString(content);
        foreach (var name in new[] { "IEOT", "EOIE", "UNTR" })
        {
            Assert.Contains(name, text, StringComparison.Ordinal);
        }

        var expected = git.Git("ls-files", "--stage", "--debug");
        var written = IndexSample.Write(IndexSample.Parse(content));
        File.WriteAllBytes(git.GetIndexPath(), written);
        Assert.Equal(expected, git.Git("ls-files", "--stage", "--debug"));
        Assert.Equal("", git.Git("fsck", "--strict", "--no-dangling"));
        text = Encoding.Latin1.GetString(written);
        Assert.DoesNotContain("UNTR", text, StringComparison.Ordinal);
        Assert.DoesNotContain("EOIE", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Split_and_sparse_indexes_are_refused()
    {
        using var git = CreateRepository(GitHashAlgorithm.Sha1);
        git.Git("commit", "-q", "-m", "1");
        git.Git("update-index", "--split-index");
        CheckRefused(GitFeature.SplitIndex);
        git.Git("update-index", "--no-split-index");
        git.OpenIndex().Read(IndexSample.Token);
        git.Git("sparse-checkout", "init", "--cone", "--sparse-index");
        CheckRefused(GitFeature.SparseIndex);

        // The settings alone prevent writing, not reading.
        git.Git("sparse-checkout", "disable");
        git.Git("config", "core.splitIndex", "true");
        git.OpenIndex().Read(IndexSample.Token);
        Assert.Equal(
            GitFeature.SplitIndex,
            Assert.Throws<GitFeatureNotSupportedException>(() => git.OpenIndex().Lock(IndexSample.Token)).Feature);
        Assert.False(File.Exists(git.GetIndexPath() + ".lock"));

        void CheckRefused(GitFeature feature)
        {
            var before = File.ReadAllBytes(git.GetIndexPath());
            Assert.Equal(feature, Assert.Throws<GitFeatureNotSupportedException>(() => git.OpenIndex().Read(IndexSample.Token)).Feature);
            Assert.Equal(feature, Assert.Throws<GitFeatureNotSupportedException>(() => git.OpenIndex().Lock(IndexSample.Token)).Feature);
            Assert.Equal(before, File.ReadAllBytes(git.GetIndexPath()));
            Assert.False(File.Exists(git.GetIndexPath() + ".lock"));
        }
    }

    [Fact]
    public void Unknown_extension_is_refused_only_if_it_is_required()
    {
        var content = IndexSample.Write(Create(new IndexEntry("a", GitFileMode.File, Id)));
        Assert.Equal(1, IndexSample.Parse(AddExtension(content, "ABCD")).Entries.Length);
        Assert.Contains(
            "abcd",
            Assert.Throws<GitFeatureNotSupportedException>(() => IndexSample.Parse(AddExtension(content, "abcd"))).Message,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void Long_paths_are_kept(int version)
    {
        using var git = new TestRepository();
        var index = new StagingIndex(GitHashAlgorithm.Sha1);
        var expected = new List<string>();
        foreach (var length in new[] { 1, 200, 4094, 4095, 4096, 9000 })
        {
            // Names of at most 200 bytes, because of the limits of the systems.
            var path = string.Join('/', new string('a', length).Chunk(200).Select(c => new string(c))) + length;
            index.Add(new IndexEntry(path, GitFileMode.File, Id));
            expected.Add(path);
        }

        File.WriteAllBytes(git.GetIndexPath(), IndexSample.Write(index, version));
        Assert.Equal(expected.Order(StringComparer.Ordinal), git.Git("ls-files").Split('\n'));

        git.Git("update-index", "--force-write-index");
        Assert.Equal(index.Entries.ToArray().Select(e => e.Path), git.OpenIndex().Read(IndexSample.Token).Entries.ToArray().Select(e => e.Path));
    }

    [Theory]
    [InlineData(".git/config")]
    [InlineData("a/.GIT/x")]
    [InlineData("a/../b")]
    [InlineData("/a")]
    [InlineData("a//b")]
    [InlineData("a/")]
    [InlineData("./a")]
    [InlineData("git~1/a")]
    [InlineData("a\\.git\\b")]
    [InlineData(".g\u200cit/a")]
    [InlineData("")]
    public void Dangerous_paths_are_refused(string path)
    {
        var entry = new IndexEntry(path, GitFileMode.File, Id);
        Assert.Throws<ArgumentException>(() => new StagingIndex(GitHashAlgorithm.Sha1).Add(entry));
        Assert.Throws<GitInvalidDataException>(() => IndexSample.Parse(IndexSample.Write(Create(entry))));
    }

    [Fact]
    public void Inconsistent_entries_are_refused()
    {
        var a = new IndexEntry("a", GitFileMode.File, Id);
        var inside = a with { Path = "a/b" };
        CheckRefused(a, a);
        CheckRefused(a with { Path = "b" }, a);
        CheckRefused(a, a with { Stage = 1 });
        CheckRefused(a with { Stage = 2 }, a with { Stage = 1 });
        CheckRefused(a, inside);
        CheckRefused(a, a with { Path = "a-" }, inside);
        CheckRefused(a with { Mode = (GitFileMode)0x81B4 });

        // Git produces this for a conflict between a file and a directory.
        Assert.Equal(2, IndexSample.Parse(IndexSample.Write(Create(a with { Stage = 2 }, inside))).Entries.Length);

        static void CheckRefused(params IndexEntry[] entries) =>
            Assert.Throws<GitInvalidDataException>(() => IndexSample.Parse(IndexSample.Write(Create(entries))));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void Damaged_index_is_refused_or_read(int version)
    {
        var index = Create(
            new IndexEntry("a/b", GitFileMode.File, Id),
            new IndexEntry("a/c", GitFileMode.File, Id) { IsIntentToAdd = true },
            new IndexEntry("d", GitFileMode.File, Id) { Stage = 1 },
            new IndexEntry("d", GitFileMode.File, Id) { Stage = 2 });
        index.CacheTree = new CacheTree();
        index.CacheTree.GetChild("a").Set(Id, 2);
        index.ResolveUndo = new ResolveUndo();
        index.ResolveUndo.Record(new IndexEntry("e", GitFileMode.File, Id) { Stage = 1 });
        var content = IndexSample.Write(index, version);
        Assert.NotNull(IndexSample.Parse(content).CacheTree);

        var damaged = (byte[])content.Clone();
        damaged[20]++;
        Assert.Throws<GitInvalidDataException>(() => IndexSample.Parse(damaged));

        var random = new Random(version);
        for (var i = 0; i < 15_000; i++)
        {
            damaged = (byte[])content.Clone();
            for (var count = random.Next(1, 4); count > 0; count--)
            {
                damaged[random.Next(damaged.Length - 20)] = (byte)(random.Next(3) == 0 ? random.Next(256) : random.Next(4) * 85);
            }

            if (random.Next(4) == 0)
            {
                damaged = damaged[..random.Next(damaged.Length)];
            }

            try
            {
                // Without a checksum, so that the damage is not detected at once.
                damaged.AsSpan(Math.Max(0, damaged.Length - 20)).Clear();
                var read = IndexSample.Parse(damaged);
                if (!read.Entries.ToArray().Any(e => e.Id.IsNull))
                {
                    IndexSample.Parse(IndexSample.Write(read));
                }
            }
            catch (GitException)
            {
                // Expected: anything else is a bug.
            }
        }
    }

    [Fact]
    public void Announced_sizes_are_not_trusted()
    {
        var content = IndexSample.Write(Create(new IndexEntry("a", GitFileMode.File, Id)));
        BinaryPrimitives.WriteUInt32BigEndian(content.AsSpan(8), uint.MaxValue);
        content.AsSpan(content.Length - 20).Clear();
        Assert.Throws<GitInvalidDataException>(() => IndexSample.Parse(content));
    }

    [Fact]
    public void Compressed_paths_cannot_fill_the_memory()
    {
        // Each path only adds one byte to the previous one.
        const int Count = 60_000;
        using var stream = new MemoryStream();
        Span<byte> header = stackalloc byte[12];
        "DIRC"u8.CopyTo(header);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], 4);
        BinaryPrimitives.WriteInt32BigEndian(header[8..], Count);
        stream.Write(header);
        var entry = new byte[40 + 20 + 2 + 1 + 2];
        BinaryPrimitives.WriteInt32BigEndian(entry.AsSpan(24), (int)GitFileMode.File);
        for (var i = 1; i <= Count; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(entry.AsSpan(60), (ushort)Math.Min(i, 0xFFF));
            entry[63] = (byte)'a';
            stream.Write(entry);
        }

        stream.Write(new byte[20]);
        Assert.Throws<GitInvalidDataException>(() => IndexSample.Parse(stream.ToArray()));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void Large_index_is_read_quickly(int version)
    {
        var entries = Enumerable.Range(0, 100_000)
            .Select(i => new IndexEntry($"src/directory{i / 1000:D3}/sub{i / 50 % 20:D2}/file{i:D6}.cs", GitFileMode.File, Id))
            .ToArray();
        var content = IndexSample.Write(Create(entries), version);
        IndexSample.Parse(content);

        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var watch = Stopwatch.StartNew();
        var index = IndexSample.Parse(content);
        watch.Stop();
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        TestContext.Current.TestOutputHelper?.WriteLine($"{watch.ElapsedMilliseconds} ms, {allocated / entries.Length} bytes per entry");

        Assert.Equal(entries.Length, index.Entries.Length);
        Assert.InRange(allocated / entries.Length, 0, 500);
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(3));
    }

    internal static StagingIndex Create(params IndexEntry[] entries) => new(GitHashAlgorithm.Sha1, [.. entries]);

    private static void SetIndexInfo(TestRepository git, string lines) =>
        git.GitWithInput(Encoding.UTF8.GetBytes(lines), "update-index", "--index-info");

    private static TestRepository CreateRepository(GitHashAlgorithm algorithm)
    {
        var git = new TestRepository(algorithm);
        foreach (var path in new[] { "a/file", "a/z/file", "bb/1", "ccc/1", "b", "c" })
        {
            git.WriteFile(path, path);
        }

        git.Git("add", ".");
        return git;
    }

    private static byte[] AddExtension(byte[] content, string name)
    {
        byte[] result = [.. content[..^20], .. Encoding.ASCII.GetBytes(name), 0, 0, 0, 3, 1, 2, 3];
#pragma warning disable CA5350 // The format requires SHA-1.
        return [.. result, .. SHA1.HashData(result)];
#pragma warning restore CA5350
    }
}
