using System.Text;
using GitEngineSharp.Core.Tests.Staging;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.WorkingTree;

/// <summary>What is hidden is that of Git, which is asked for each case.</summary>
public sealed class SubmoduleSettingsTests : IDisposable
{
    private const string AllInFile = "[submodule \"n\"]\n\tpath = sub\n\tignore = all\n";

    private readonly TestRepository _git = StatusSample.Create();

    public SubmoduleSettingsTests()
    {
        _git.Git("init", "-q", "sub");
        _git.WriteFile("sub/file", "1");
        _git.Git("-C", "sub", "add", ".");
        _git.Git("-C", "sub", "commit", "-q", "-m", "1");
        _git.Git("-C", "sub", "commit", "-q", "--allow-empty", "-m", "2");
        _git.Git("add", "sub");
        _git.Git("commit", "-q", "-m", "1");

        // Only the submodule matters here.
        Directory.CreateDirectory(Path.Join(_git.Path, ".git", "info"));
        File.WriteAllText(Path.Join(_git.Path, ".git", "info", "exclude"), ".gitmodules\n");
    }

    public void Dispose() => _git.Dispose();

    [Fact]
    public void Precedence_is_that_of_Git()
    {
        string?[] values = [null, "none", "untracked", "dirty", "all"];
        foreach (var state in new[] { "modified", "moved" })
        {
            if (state == "modified")
            {
                _git.WriteFile("sub/file", "changed");
            }
            else
            {
                _git.Git("-C", "sub", "checkout", "-q", "-f", "HEAD~1");
            }

            foreach (var (diff, file, local) in values.SelectMany(d => values.SelectMany(f => new[] { null, "none", "dirty", "all" }.Select(l => (d, f, l)))))
            {
                // Each Git process takes time: the combinations of two sources are enough.
                if (diff is not null && file is not null && local is not null)
                {
                    continue;
                }

                Set("diff.ignoreSubmodules", diff);
                Set("submodule.n.ignore", local);
                WriteModules($"[submodule \"n\"]\n\tpath = sub\n{(file is null ? "" : $"\tignore = {file}\n")}");
                Check($"{state} {diff} {file} {local}");
            }
        }
    }

    [Fact]
    public void Setting_needs_the_path_in_the_file_of_submodules()
    {
        _git.Git("-C", "sub", "checkout", "-q", "HEAD~1");
        _git.Git("config", "submodule.n.ignore", "all");
        _git.Git("config", "submodule.sub.ignore", "all");
        Assert.True(IsShown());
        Check("no file");
        WriteModules("[submodule \"n\"]\n\tpath = other\n");
        Check("other path");
    }

    [Theory]
    [InlineData("[submodule \"n\"]\n path = sub\n ignore = all\n[submodule \"m\"]\n path = sub\n", true)]
    [InlineData("[submodule \"n\"]\n path = sub\n[submodule \"m\"]\n path = sub\n ignore = all\n", false)]
    [InlineData("[submodule \"n\"]\n path = sub\n path = other\n ignore = all\n", true)]
    [InlineData("[submodule \"n\"]\n path = sub\n ignore = all\n ignore = none\n", true)]
    [InlineData("[submodule \"n\"]\n path = sub\n ignore = all\n ignore = unknown\n", false)]
    [InlineData("[submodule \"n\"]\n path = sub/\n ignore = all\n", true)]
    [InlineData("[SubModule \"n\"]\n Path = sub\n IGNORE = all\n", false)]
    [InlineData("[submodule \"../n\"]\n path = sub\n ignore = all\n", true)]
    [InlineData("[submodule \"a\\\\..\\\\n\"]\n path = sub\n ignore = all\n", true)]
    [InlineData("[submodule \"\"]\n path = sub\n ignore = all\n", true)]
    [InlineData("[submodule]\n path = sub\n ignore = all\n", true)]
    [InlineData("[other \"n\"]\n path = sub\n ignore = all\n", true)]
    [InlineData("[include]\n path = sub/file\n", true)]
    public void File_of_submodules_is_read_like_Git(string content, bool isShown)
    {
        _git.Git("-C", "sub", "checkout", "-q", "HEAD~1");
        WriteModules(content);
        Assert.Equal(isShown, IsShown());
        Check(content);
    }

    [Fact]
    public void File_of_submodules_is_also_read_in_the_index_and_the_last_commit()
    {
        _git.Git("-C", "sub", "checkout", "-q", "HEAD~1");
        WriteModules(AllInFile);
        _git.Git("add", "-f", ".gitmodules");
        File.Delete(Path.Join(_git.Path, ".gitmodules"));
        Assert.False(IsShown());
        Check("index");

        _git.Git("commit", "-q", "-m", "2");
        _git.Git("rm", "-q", "--cached", ".gitmodules");
        Assert.False(IsShown());
        Check("last commit");
    }

    [Fact]
    public void Everything_is_hidden_except_conflicts_and_the_index()
    {
        WriteModules(AllInFile);
        var ids = _git.Git("-C", "sub", "rev-list", "HEAD").Split('\n');
        _git.Git("update-index", "--cacheinfo", $"160000,{ids[1]},sub");
        var entry = Assert.Single(_git.CheckStatus().Entries);
        Assert.Equal((GitFileStatus.Modified, GitFileStatus.Unchanged), (entry.IndexStatus, entry.WorkingTreeStatus));

        _git.Git("update-index", "--force-remove", "sub");
        _git.GitWithInput(
            Encoding.ASCII.GetBytes($"160000 {ids[0]} 1\tsub\n160000 {ids[1]} 2\tsub\n160000 {ids[0]} 3\tsub\n"), "update-index", "--index-info");
        Assert.Equal(GitConflictKind.BothModified, Assert.Single(_git.GetStatus().Entries).Conflict);

        _git.Git("reset", "-q");
        Directory.Move(Path.Join(_git.Path, "sub"), Path.Join(_git.Root, "moved"));
        Assert.True(_git.CheckStatus().IsClean);
        _git.WriteFile("sub", "a file");
        Assert.True(_git.CheckStatus().IsClean);
        WriteModules(AllInFile.Replace("all", "dirty", StringComparison.Ordinal));
        Assert.Equal(GitFileStatus.TypeChanged, Assert.Single(_git.CheckStatus().Entries).WorkingTreeStatus);
    }

    [Theory]
    [InlineData("[submodule \"n\"]\n path = sub\n ignore\n")]
    [InlineData("[submodule \"n\"]\n path\n")]
    [InlineData("[submodule \"n\"\n")]
    public void Invalid_file_of_submodules_is_refused(string content)
    {
        WriteModules(content);
        Assert.NotEqual(0, _git.TryRun("status").ExitCode);
        Assert.Throws<GitInvalidDataException>(() => _git.GetStatus());
    }

    [Theory]
    [InlineData("diff.ignoreSubmodules")]
    [InlineData("submodule.n.ignore")]
    public void Invalid_setting_is_refused(string key)
    {
        WriteModules("[submodule \"n\"]\n path = sub\n");
        _git.Git("config", key, "ALL");
        Assert.NotEqual(0, _git.TryRun("status").ExitCode);
        Assert.Throws<GitInvalidDataException>(() => _git.GetStatus());
    }

    [Fact]
    public void Dangerous_file_of_submodules_is_refused()
    {
        var path = Path.Join(_git.Path, ".gitmodules");
        using (var file = File.Create(path))
        {
            file.SetLength((16 * 1024 * 1024) + 1);
        }

        Assert.Contains("too large", Assert.Throws<GitInvalidDataException>(() => _git.GetStatus()).Message, StringComparison.Ordinal);
        _git.Git("add", "-f", ".gitmodules");
        File.Delete(path);
        Assert.Contains("too large", Assert.Throws<GitInvalidDataException>(() => _git.GetStatus()).Message, StringComparison.Ordinal);
        _git.Git("reset", "-q");

    }

    [Fact]
    public void Unusable_file_of_submodules_hides_nothing()
    {
        _git.Git("-C", "sub", "checkout", "-q", "HEAD~1");
        var path = Path.Join(_git.Path, ".gitmodules");
        Directory.CreateDirectory(path);
        Assert.True(IsShown());
        Check("directory");
        Directory.Delete(path);

        // Markers of a conflict.
        var id = _git.GitWithInput(Encoding.ASCII.GetBytes(AllInFile), "hash-object", "-w", "--stdin").Trim();
        _git.GitWithInput(Encoding.ASCII.GetBytes($"100644 {id} 2\t.gitmodules\n100644 {id} 3\t.gitmodules\n"), "update-index", "--index-info");
        WriteModules($"<<<<<<< ours\n{AllInFile}=======\n>>>>>>> theirs\n");
        Assert.True(IsShown());
        Assert.Contains("sub", _git.Git("status", "--porcelain"), StringComparison.Ordinal);
        _git.Git("rm", "-q", "--cached", ".gitmodules");
        File.Delete(path);

        if (!OperatingSystem.IsWindows())
        {
            File.WriteAllText(Path.Join(_git.Root, "outside"), AllInFile);
            File.CreateSymbolicLink(path, "../outside");
            Assert.True(IsShown());
        }
    }

    private void Set(string key, string? value)
    {
        if (value is null)
        {
            _git.TryRun("config", "--unset", key);
        }
        else
        {
            _git.Git("config", key, value);
        }
    }

    private void WriteModules(string content) => File.WriteAllText(Path.Join(_git.Path, ".gitmodules"), content);

    private bool IsShown() => _git.GetStatus().Entries.Any(e => e.Path == "sub" && e.WorkingTreeStatus != GitFileStatus.Unchanged);

    /// <summary>What Git hides is not shown, and what it shows is.</summary>
    private void Check(string description)
    {
        var isShownByGit = _git.Git("status", "--porcelain", "--", "sub").Length > 0;
        Assert.True(isShownByGit == IsShown(), description);
    }
}
