using System.Text;
using GitEngineSharp.Core.Tests.Staging;
using GitEngineSharp.Tests;
using GitEngineSharp.WorkingTree;

namespace GitEngineSharp.Core.Tests.WorkingTree;

/// <summary>Checks out commits made to write outside the working directory, or in the repository itself.</summary>
public sealed class HostileCheckoutTests
{
    private static CancellationToken Token => CheckoutSample.Token;

    [Theory]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("")]
    [InlineData(".git")]
    [InlineData(".GIT")]
    [InlineData(".git ")]
    [InlineData(".git.")]
    [InlineData("git~1")]
    [InlineData(".git::$INDEX_ALLOCATION")]
    [InlineData(".g\u200cit")]
    [InlineData("../outside")]
    [InlineData("/outside")]
    [InlineData("..\\outside")]
    public async Task Dangerous_name_is_refused(string name)
    {
        using var git = CheckoutSample.Create();
        git.Commit(("file", "1"));
        var blob = WriteBlob(git, "hostile");
        var directory = WriteTree(git, ("100644", "config", blob));
        foreach (var tree in new[]
        {
            WriteTree(git, ("100644", name, blob)), WriteTree(git, ("40000", name, directory)), WriteTree(git, ("120000", name, blob)),
            WriteTree(git, ("40000", "dir", WriteTree(git, ("40000", name, directory)))),
        })
        {
            // On Linux, Git accepts this name. The backslash is then an ordinary character.
            if (name.Contains('\\', StringComparison.Ordinal) && !OperatingSystem.IsWindows())
            {
                continue;
            }

            await CheckRefusedAsync<GitException>(git, tree);
        }
    }

    [Fact]
    public async Task Name_that_is_too_long_is_refused_before_any_change()
    {
        using var git = CheckoutSample.Create();
        git.Commit(("removed", "1"));
        var blob = WriteBlob(git, "x");
        var tree = WriteTree(git, ("100644", "b", blob), ("40000", "d", WriteTree(git, ("100644", new string('n', 300), blob))));
        await CheckRefusedAsync<GitException>(git, tree);
    }

    [Theory]
    [InlineData("dir", true)]
    [InlineData("./dir/../dir/", true)]
    [InlineData("dir\\deep", true)]
    [InlineData("file", false)]
    [InlineData("missing", false)]
    [InlineData("link", false)]
    [InlineData("link/deep", false)]
    [InlineData("../outside", false)]
    [InlineData("/", false)]
    [InlineData("//server/share", false)]
    [InlineData("\\\\server\\share", false)]
    [InlineData("\\\\?\\UNC\\server\\share", false)]
    [InlineData("c:dir", false)]
    public void Kind_of_a_link_is_found_without_leaving_the_working_directory(string target, bool isDirectory)
    {
        using var git = CheckoutSample.Create();
        git.WriteFile("dir/deep/file", "1");
        git.WriteFile("file", "1");
        Directory.CreateSymbolicLink(Path.Join(git.Path, "link"), "dir");
        Assert.Equal(isDirectory, new WorkingTreeWriter(git.Path).IsLinkToDirectory("new", target));
    }

    [Theory]
    [InlineData("con")]
    [InlineData("nul.txt")]
    [InlineData("a.")]
    [InlineData("a ")]
    [InlineData("a:b")]
    [InlineData("a?")]
    public async Task Name_that_Windows_does_not_allow_is_refused_there(string name)
    {
        using var git = CheckoutSample.Create();
        git.Commit(("file", "1"));
        var tree = WriteTree(git, ("100644", name, WriteBlob(git, "x")));
        if (OperatingSystem.IsWindows())
        {
            await CheckRefusedAsync<GitException>(git, tree);
            return;
        }

        using var repository = git.OpenRepository();
        await repository.SwitchToCommitAsync(WriteCommit(git, tree), false, Token);
        Assert.Equal("x", File.ReadAllText(Path.Join(git.Path, name)));
    }

    [Fact]
    public async Task Link_is_never_followed_even_if_the_commit_contains_files_behind_it()
    {
        using var git = CheckoutSample.Create();
        git.Commit(("file", "1"));
        var outside = Directory.CreateDirectory(Path.Join(git.Root, "outside")).FullName;
        var link = WriteBlob(git, outside);
        var blob = WriteBlob(git, "hostile");
        var directory = WriteTree(git, ("100644", "x", blob));

        // The same name twice, in both orders, then with other cases.
        await CheckRefusedAsync<GitException>(git, WriteTree(git, ("120000", "a", link), ("40000", "a", directory)));
        await CheckRefusedAsync<GitException>(git, WriteTree(git, ("40000", "a", directory), ("120000", "a", link)));
        await CheckRefusedAsync<GitException>(git, WriteTree(git, ("120000", "a", link), ("100644", "a.b", blob), ("40000", "a", directory)));
        await CheckRefusedAsync<GitException>(git, WriteTree(git, ("120000", "a", link), ("100644", "a/x", blob)));
        git.Git("config", "core.ignoreCase", "true");
        await CheckRefusedAsync<GitException>(git, WriteTree(git, ("120000", "A", link), ("40000", "a", directory)));
        await CheckRefusedAsync<GitException>(git, WriteTree(git, ("40000", "A", directory), ("120000", "a", link)));
        await CheckRefusedAsync<GitException>(git, WriteTree(git, ("100644", "A", blob), ("100644", "a", blob)));
        var links = WriteTree(git, ("120000", "SUB", link), ("40000", "sub", directory));
        await CheckRefusedAsync<GitException>(git, WriteTree(git, ("40000", "dir", links)));
        Assert.Empty(Directory.GetFileSystemEntries(outside));

        // Two directories whose names differ by their case are only one directory: this is allowed.
        var other = WriteTree(git, ("100644", "y", blob));
        using var repository = git.OpenRepository();
        await repository.SwitchToCommitAsync(WriteCommit(git, WriteTree(git, ("40000", "A", directory), ("40000", "a", other))), false, Token);

        // A collision that is already there prevents nothing else.
        if (OperatingSystem.IsLinux())
        {
            git.Git("switch", "-q", "main");
            git.Git("config", "core.ignoreCase", "false");
            git.Commit(("B", "1"), ("b", "1"));
            git.Git("config", "core.ignoreCase", "true");
            var last = git.Commit(("c", "1"));
            git.Git("reset", "-q", "--hard", "HEAD~");
            await repository.ResetAsync(last, GitResetMode.Hard, Token);
        }
    }

    [Fact]
    public async Task Files_behind_a_link_of_the_user_are_not_changed()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var git = CheckoutSample.Create();
        var first = git.Commit(("dir/a", "1"), ("dir/sub/b", "1"), ("file", "1"));
        var second = git.Commit(("dir/a", "2"), ("dir/sub/b", null), ("dir/new", "2"));
        var outside = Directory.CreateDirectory(Path.Join(git.Root, "outside")).FullName;
        foreach (var (reset, start, end) in new[] { (false, first, second), (false, second, first), (true, first, second), (true, second, first) })
        {
            git.Git("reset", "-q", "--hard", start.ToString());
            File.WriteAllText(Path.Join(outside, "a"), "mine");
            Directory.CreateDirectory(Path.Join(outside, "sub"));
            File.WriteAllText(Path.Join(outside, "sub", "b"), "mine");
            Directory.Delete(Path.Join(git.Path, "dir"), recursive: true);
            File.CreateSymbolicLink(Path.Join(git.Path, "dir"), outside);
            var before = CheckoutSample.DescribeFiles(outside);
            using var repository = git.OpenRepository();
            if (reset)
            {
                await repository.ResetAsync(end, GitResetMode.Hard, Token);
                Assert.Equal("", git.Git("status", "--porcelain"));
                Assert.Null(new FileInfo(Path.Join(git.Path, "dir")).LinkTarget);
            }
            else
            {
                await git.AssertRefusedAsync<GitCheckoutConflictException>(() => repository.ResetAsync(end, GitResetMode.Keep, Token));
            }

            Assert.Equal(before, CheckoutSample.DescribeFiles(outside));
        }

        // Neither does the deletion of a directory.
        git.Git("reset", "-q", "--hard", first.ToString());
        File.Delete(Path.Join(git.Path, "file"));
        Directory.CreateDirectory(Path.Join(git.Path, "file", "sub"));
        File.CreateSymbolicLink(Path.Join(git.Path, "file", "sub", "link"), outside);
        using var last = git.OpenRepository();
        await last.RestoreAsync(["file"], null, Token);
        Assert.Equal("1", File.ReadAllText(Path.Join(git.Path, "file")));
        Assert.True(File.Exists(Path.Join(outside, "a")));
    }

    [Fact]
    public async Task Invalid_object_is_refused_before_any_change()
    {
        using var git = CheckoutSample.Create();
        git.Commit(("file", "1"));
        var blob = WriteBlob(git, "x");
        var missing = ObjectId.Parse(new string('1', 40));
        await CheckRefusedAsync<GitObjectNotFoundException>(git, WriteTree(git, ("100644", "a", blob), ("100644", "b", missing)));
        await CheckRefusedAsync<GitObjectNotFoundException>(git, WriteTree(git, ("100644", "a", blob), ("40000", "b", missing)));
        await CheckRefusedAsync<GitInvalidDataException>(git, WriteTree(git, ("100644", "a", blob), ("100644", "b", git.Resolve("HEAD^{tree}"))));
        if (!OperatingSystem.IsWindows())
        {
            foreach (var target in new[] { "", "a\0b", "\u00ff", new string('a', 5000) })
            {
                var link = WriteObject(git, "blob", Encoding.Latin1.GetBytes(target));
                await CheckRefusedAsync<GitInvalidDataException>(git, WriteTree(git, ("100644", "a", blob), ("120000", "b", link)));
            }
        }

        // An attribute that cannot be read must not be ignored.
        var attributes = WriteBlob(git, "* working-tree-encoding=unknown\n");
        await CheckRefusedAsync<GitException>(git, WriteTree(git, ("100644", ".gitattributes", attributes), ("100644", "b", blob)));
    }

    private static async Task CheckRefusedAsync<T>(TestRepository git, ObjectId tree)
        where T : GitException
    {
        var commit = WriteCommit(git, tree);
        var before = CheckoutSample.DescribeFiles(git.Root);
        using (var repository = git.OpenRepository())
        {
            await git.AssertRefusedAsync<T>(() => repository.SwitchToCommitAsync(commit, false, Token));
            await git.AssertRefusedAsync<T>(() => repository.SwitchToCommitAsync(commit, true, Token));
            await git.AssertRefusedAsync<T>(() => repository.ResetAsync(commit, GitResetMode.Hard, Token));
            await git.AssertRefusedAsync<T>(() => repository.RestoreAsync(["."], new GitRestoreOptions { SourceId = tree }, Token));
        }

        Assert.Equal(before, CheckoutSample.DescribeFiles(git.Root));
    }

    private static ObjectId WriteBlob(TestRepository git, string content) => WriteObject(git, "blob", Encoding.UTF8.GetBytes(content));

    private static ObjectId WriteCommit(TestRepository git, ObjectId tree) =>
        WriteObject(git, "commit", Encoding.ASCII.GetBytes($"tree {tree}\nauthor A <a@b> 1 +0000\ncommitter A <a@b> 1 +0000\n\nm"));

    private static ObjectId WriteTree(TestRepository git, params (string Mode, string Name, ObjectId Id)[] entries)
    {
        using var content = new MemoryStream();
        foreach (var (mode, name, id) in entries)
        {
            content.Write(Encoding.UTF8.GetBytes($"{mode} {name}\0"));
            content.Write(Convert.FromHexString(id.ToString()));
        }

        return WriteObject(git, "tree", content.ToArray());
    }

    /// <summary>Writes an object, even if Git does not accept it.</summary>
    private static ObjectId WriteObject(TestRepository git, string type, byte[] content)
    {
        byte[] value = [.. Encoding.ASCII.GetBytes($"{type} {content.Length}\0"), .. content];
#pragma warning disable CA5350 // This is how Git names objects.
        var id = Convert.ToHexStringLower(System.Security.Cryptography.SHA1.HashData(value));
#pragma warning restore CA5350
        var path = Path.Join(git.Path, ".git", "objects", id[..2], id[2..]);
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var stream = new System.IO.Compression.ZLibStream(File.Create(path), System.IO.Compression.CompressionLevel.Fastest);
            stream.Write(value);
        }

        return ObjectId.Parse(id);
    }
}
