using GitEngineSharp.Repositories;
using GitEngineSharp.Staging;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.Staging;

public sealed class IndexFileTests : IDisposable
{
    private static readonly DateTime Old = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly TestRepository _git = new();

    public void Dispose() => _git.Dispose();

    [Fact]
    public void Version_of_a_new_index_follows_the_configuration()
    {
        Check(2);
        Check(4, "index.version", "4");
        Check(2, "index.version", "9");
        Check(2, "index.version", "3");
        Check(4, "feature.manyFiles", "true");

        // The version of an existing index does not change.
        _git.Git("config", "index.version", "2");
        _git.OpenIndex().Change(i => i.Add(CreateEntry("other")));
        Assert.Equal(4, _git.OpenIndex().Read(IndexSample.Token).Version);
        _git.Git("hash-object", "-w", "-t", "blob", Path.Join(_git.Root, "empty.config"));
        Assert.Equal("", _git.Git("fsck", "--no-dangling"));

        void Check(int version, params string[] setting)
        {
            File.Delete(_git.GetIndexPath());
            if (setting.Length > 0)
            {
                _git.Git(["config", .. setting]);
            }

            _git.OpenIndex().Change(i => i.Add(CreateEntry("file")));
            var index = _git.OpenIndex().Read(IndexSample.Token);
            Assert.Equal(version, index.Version);
            Assert.Equal(setting is ["feature.manyFiles", _], index.Fingerprint.Checksum.IsNull);
            Assert.Equal("file", _git.Git("ls-files"));
            if (setting.Length > 0)
            {
                _git.Git("config", "--unset", setting[0]);
            }
        }
    }

    [Fact]
    public void Locked_index_is_not_changed()
    {
        var file = _git.OpenIndex();
        using (var locked = file.Lock(IndexSample.Token))
        {
            Assert.Throws<GitLockedException>(() => file.Lock(IndexSample.Token));
            Assert.NotEqual(0, _git.TryRun("update-index", "--force-write-index").ExitCode);
            locked.Index.Add(CreateEntry("lost"));
        }

        Assert.False(File.Exists(_git.GetIndexPath()));
        Assert.False(File.Exists(_git.GetIndexPath() + ".lock"));
    }

    [Fact]
    public void Change_of_another_program_is_not_lost()
    {
        var file = _git.OpenIndex();
        var earlier = file.Read(IndexSample.Token);
        using (var locked = file.Lock(IndexSample.Token))
        {
            Assert.True(locked.IsSameAs(earlier));
        }

        _git.WriteFile("git", "");
        _git.Git("add", "git");
        using (var locked = file.Lock(IndexSample.Token))
        {
            Assert.False(locked.IsSameAs(earlier));
            locked.Index.Add(CreateEntry("library"));
            locked.Commit(IndexSample.Token);
        }

        Assert.Equal("git\nlibrary", _git.Git("ls-files"));
    }

    [Fact]
    public void Unchanged_index_is_not_written()
    {
        _git.WriteFile("file", "");
        _git.Git("add", ".");
        _git.Git("update-index", "--force-untracked-cache");
        var before = File.ReadAllBytes(_git.GetIndexPath());
        _git.OpenIndex().Change(i => Assert.False(i.Remove("missing")));
        Assert.Equal(before, File.ReadAllBytes(_git.GetIndexPath()));
        Assert.False(File.Exists(_git.GetIndexPath() + ".lock"));
    }

    [Fact]
    public void Index_can_be_replaced_by_a_tree()
    {
        _git.WriteFile("dir/file", "");
        _git.Git("add", ".");
        var id = ObjectId.Parse(_git.Git("write-tree"));
        _git.WriteFile("other", "");
        _git.Git("add", ".");
        _git.Git("update-index", "--index-version", "4");
        using (var locked = _git.OpenIndex().Lock(IndexSample.Token))
        {
            locked.Index = IndexTreeReader.Read(ReadTree(id, IndexSample.Token), ReadTree, IndexSample.Token);
            locked.Commit(IndexSample.Token);
        }

        Assert.Equal("dir/file", _git.Git("ls-files"));
        Assert.Equal(4, _git.OpenIndex().Read(IndexSample.Token).Version);
        Assert.Equal(id.ToString(), _git.Git("write-tree"));

        GitTree ReadTree(ObjectId tree, CancellationToken cancellationToken) => GitTree.Parse(_git.Run([], "cat-file", "tree", tree.ToString()));
    }

    [Fact]
    public void Shared_permissions_and_hardening_are_applied()
    {
        _git.Git("config", "core.sharedRepository", "0660");
        _git.Git("config", "core.fsync", "index");
        Assert.True(_git.OpenIndex().Settings.IsHardened);
        _git.OpenIndex().Change(i => i.Add(CreateEntry("file")));
        Assert.Equal("file", _git.Git("ls-files"));
        if (!OperatingSystem.IsWindows())
        {
            const UnixFileMode Expected = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.GroupWrite;
            Assert.Equal(Expected, File.GetUnixFileMode(_git.GetIndexPath()));
        }
    }

    [Fact]
    public void Worktree_has_its_own_index()
    {
        _git.WriteFile("file", "");
        _git.Git("add", ".");
        _git.Git("commit", "-q", "-m", "1");
        var path = Path.Join(_git.Root, "other");
        _git.Git("worktree", "add", "-q", path);
        var environment = RepositoryEnvironment.Read(
            name => name switch { "GIT_CONFIG_NOSYSTEM" => "1", "GIT_CONFIG_GLOBAL" => Path.Join(_git.Root, "empty.config"), _ => null });
        var repository = DiskRepository.Open(path, new GitRepositoryOptions(), environment with { IsOwned = _ => true });
        IndexFile.Create(repository).Change(i => i.Add(CreateEntry("new")));
        Assert.Equal("file\nnew", _git.Git("-C", path, "ls-files"));
        Assert.Equal("file", _git.Git("ls-files"));
    }

    [Fact]
    public void Stamps_never_hide_a_change_from_Git()
    {
        _git.WriteFile("file", "content");
        _git.Git("add", ".");
        _git.Git("commit", "-q", "-m", "1");
        var path = Path.Join(_git.Path, "file");
        File.SetLastWriteTimeUtc(path, Old);
        _git.OpenIndex().Change(i => i.SetStamp("file", FileState.Read(path)!.Value.Stamp));

        // Everything that "minimal" compares is there. Otherwise, Git compares the content, then completes the properties.
        Assert.Equal("", _git.Git("-c", "core.checkStat=minimal", "diff-files"));
        Assert.Equal("", _git.Git("status", "--porcelain"));
        Assert.Equal("", _git.Git("diff-files"));

        _git.OpenIndex().Change(i => i.SetStamp("file", FileState.Read(path)!.Value.Stamp with { ChangeSeconds = 0 }));
        File.WriteAllText(path, "Content");
        Assert.Equal(" M file", _git.Git("status", "--porcelain"));
    }

    [Fact]
    public void Racy_entries_lose_their_size()
    {
        _git.WriteFile("file", "content");
        _git.WriteFile("old", "content");
        var path = Path.Join(_git.Path, "file");
        File.SetLastWriteTimeUtc(Path.Join(_git.Path, "old"), Old);
        _git.Git("add", ".");

        // The file changes during the second in which the index was written, and nothing shows it.
        var time = File.GetLastWriteTimeUtc(path);
        File.WriteAllText(path, "Content");
        File.SetLastWriteTimeUtc(path, time);
        File.SetLastWriteTimeUtc(_git.GetIndexPath(), time);

        var comparer = new FileComparer(_git.GetConfiguration());
        var index = _git.OpenIndex().Read(IndexSample.Token);
        Assert.True(index.IsRacy(index.Find("file")!));
        Assert.Equal(FileComparison.Unknown, comparer.Compare(index, index.Find("file")!, FileState.Read(path)!.Value));
        Assert.False(index.IsRacy(index.Find("old")!));

        // The new index is written later: the size must no longer be believed.
        _git.OpenIndex().Change(i => i.Add(CreateEntry("new")));
        File.SetLastWriteTimeUtc(_git.GetIndexPath(), time.AddSeconds(10));
        index = _git.OpenIndex().Read(IndexSample.Token);
        Assert.False(index.IsRacy(index.Find("file")!));
        Assert.Equal(0u, index.Find("file")!.Stamp.Size);
        Assert.Equal(7u, index.Find("old")!.Stamp.Size);
        Assert.Equal(FileComparison.Unknown, comparer.Compare(index, index.Find("file")!, FileState.Read(path)!.Value));
        Assert.Contains("AM file", _git.Git("status", "--porcelain"), StringComparison.Ordinal);

        // A file that was compared after the reading keeps its size.
        using var locked = _git.OpenIndex().Lock(IndexSample.Token);
        locked.Index.SetStamp("file", FileState.Read(path)!.Value.Stamp with { ModificationSeconds = uint.MaxValue });
        locked.Index.ForgetRacySizes(locked.Index.Fingerprint);
        Assert.Equal(7u, locked.Index.Find("file")!.Stamp.Size);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Racy_entries_lose_their_size_in_another_index(bool isFromTree)
    {
        _git.WriteFile("file", "content");
        _git.Git("add", ".");
        var tree = ObjectId.Parse(_git.Git("write-tree"));
        var path = Path.Join(_git.Path, "file");
        var time = File.GetLastWriteTimeUtc(path);
        File.WriteAllText(path, "Content");
        File.SetLastWriteTimeUtc(path, time);
        File.SetLastWriteTimeUtc(_git.GetIndexPath(), time);

        using (var locked = _git.OpenIndex().Lock(IndexSample.Token))
        {
            var original = locked.Index;
            if (isFromTree)
            {
                locked.Index = IndexTreeReader.Read(
                    GitTree.Parse(_git.Run([], "cat-file", "tree", tree.ToString())), (_, _) => throw new InvalidOperationException(), IndexSample.Token, original);
                Assert.True(locked.Index.IsRacy(locked.Index.Find("file")!));
            }
            else
            {
                locked.Index = new StagingIndex(GitHashAlgorithm.Sha1);
                locked.Index.Add(original.Find("file")!);
            }

            Assert.Equal(7u, locked.Index.Find("file")!.Stamp.Size);
            locked.Commit(IndexSample.Token);
        }

        File.SetLastWriteTimeUtc(_git.GetIndexPath(), time.AddSeconds(10));
        Assert.Equal(0u, _git.OpenIndex().Read(IndexSample.Token).Find("file")!.Stamp.Size);
        Assert.Equal("AM file", _git.Git("status", "--porcelain"));
    }

    [Fact]
    public void Directory_is_not_an_index()
    {
        Directory.CreateDirectory(_git.GetIndexPath());
        Assert.Throws<GitInvalidDataException>(() => _git.OpenIndex().Read(IndexSample.Token));
        Assert.Throws<GitInvalidDataException>(() => _git.OpenIndex().Lock(IndexSample.Token));
        Assert.False(File.Exists(_git.GetIndexPath() + ".lock"));
    }

    [Fact]
    public void Links_to_directories_are_compared()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var link = Path.Join(_git.Path, "link");
        Directory.CreateDirectory(Path.Join(_git.Path, "dir\u00e9"));
        File.CreateSymbolicLink(link, "dir\u00e9");
        _git.Git("add", "link");
        var state = FileState.Read(link)!.Value;
        Assert.Equal((GitFileMode.SymbolicLink, 5u), (state.Mode, state.Stamp.Size));
        var index = _git.OpenIndex().Read(IndexSample.Token);
        var entry = index.Find("link")!;
        Assert.Equal(5u, entry.Stamp.Size);

        // .NET replaces the bytes that are not valid UTF-8: the size is unknown, and the target must be compared.
        File.Delete(link);
        File.CreateSymbolicLink(link, "\uFFFD");
        state = FileState.Read(link)!.Value;
        Assert.Equal(0u, state.Stamp.Size);
        Assert.Equal(FileComparison.Unknown, new FileComparer(_git.GetConfiguration()).Compare(index, entry, state));
    }

    [Fact]
    public void Files_are_compared_with_entries()
    {
        _git.WriteFile("file", "content");
        _git.WriteFile("empty", "");
        var path = Path.Join(_git.Path, "file");
        File.SetLastWriteTimeUtc(path, Old);
        File.SetLastWriteTimeUtc(Path.Join(_git.Path, "empty"), Old);
        _git.Git("add", ".");
        var index = _git.OpenIndex().Read(IndexSample.Token);
        var entry = index.Find("file")!;
        var file = FileState.Read(path)!.Value;
        Assert.Equal((entry.Stamp.ModificationSeconds, 7u), (file.Stamp.ModificationSeconds, file.Stamp.Size));

        Assert.Equal(FileComparison.Same, Compare(entry, file));
        Assert.Equal(FileComparison.Same, Compare(index.Find("empty")!, FileState.Read(Path.Join(_git.Path, "empty"))!.Value));
        Assert.Equal(FileComparison.Unknown, Compare(entry, file with { Stamp = file.Stamp with { ModificationSeconds = 5 } }));
        Assert.Equal(FileComparison.DifferentSize, Compare(entry, file with { Stamp = file.Stamp with { Size = 5 } }));
        Assert.Equal(FileComparison.Unknown, Compare(entry with { Stamp = default }, file));
        Assert.Equal(FileComparison.Unknown, Compare(entry with { Stamp = default }, file with { Stamp = default }));
        Assert.Equal(FileComparison.Different, Compare(entry, file with { Mode = GitFileMode.SymbolicLink }));
        Assert.Equal(FileComparison.Different, Compare(entry with { IsIntentToAdd = true }, file));
        Assert.Equal(FileComparison.Same, Compare(entry with { IsAssumedValid = true }, file with { Stamp = default }));
        Assert.Equal(FileComparison.Same, Compare(entry with { IsSkippedInWorkTree = true }, file with { Stamp = default }));

        var link = entry with { Mode = GitFileMode.SymbolicLink };
        _git.Git("config", "core.symlinks", "true");
        Assert.Equal(FileComparison.Different, Compare(link, file));
        _git.Git("config", "core.symlinks", "false");
        Assert.Equal(FileComparison.Same, Compare(link, file));

        var executable = file with { Mode = GitFileMode.Executable };
        _git.Git("config", "core.fileMode", "false");
        Assert.Equal(FileComparison.Same, Compare(entry, executable));
        if (!OperatingSystem.IsWindows())
        {
            _git.Git("config", "core.fileMode", "true");
            Assert.Equal(FileComparison.Different, Compare(entry, executable));
        }

        _git.Git("config", "core.checkStat", "other");
        Assert.Throws<GitInvalidDataException>(() => Compare(entry, file));

        FileComparison Compare(IndexEntry value, FileState state) => new FileComparer(_git.GetConfiguration()).Compare(index, value, state);
    }

    [Fact]
    public void State_of_files_is_read()
    {
        Assert.Null(FileState.Read(Path.Join(_git.Path, "missing", "file")));
        Assert.Equal(GitFileMode.Directory, FileState.Read(_git.Path)!.Value.Mode);
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var link = Path.Join(_git.Path, "link");
        File.CreateSymbolicLink(link, "missing/é");
        _git.Git("add", "link");
        var state = FileState.Read(link)!.Value;
        Assert.Equal(GitFileMode.SymbolicLink, state.Mode);
        Assert.Equal(_git.OpenIndex().Read(IndexSample.Token).Find("link")!.Stamp.Size, state.Stamp.Size);

        _git.WriteFile("run", "");
        File.SetUnixFileMode(Path.Join(_git.Path, "run"), UnixFileMode.UserRead | UnixFileMode.UserExecute);
        Assert.Equal(GitFileMode.Executable, FileState.Read(Path.Join(_git.Path, "run"))!.Value.Mode);
    }

    [Fact]
    public void Numbers_are_truncated_like_Git()
    {
        Assert.Equal((uint.MaxValue, 500_000_000u), FileStamp.Split(DateTime.UnixEpoch.AddMilliseconds(-500)));
        Assert.Equal((1u, 100u), FileStamp.Split(DateTime.UnixEpoch.AddSeconds(1).AddTicks(1)));
        Assert.Equal(0u, FileStamp.TruncateSize(0));
        Assert.Equal(1u, FileStamp.TruncateSize((1L << 32) + 1));
        Assert.Equal(0x80000000, FileStamp.TruncateSize(1L << 33));
    }

    private static IndexEntry CreateEntry(string path) => new(path, GitFileMode.File, GitBlob.Create(Array.Empty<byte>()).Id);
}
