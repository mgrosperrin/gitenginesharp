using System.Diagnostics;
using System.Globalization;
using BenchmarkDotNet.Attributes;
using GitEngineSharp.Packs;
using GitEngineSharp.References;
using GitEngineSharp.Repositories;
using GitEngineSharp.WorkingTree;

namespace GitEngineSharp.Benchmarks;

/// <summary>Status of a working tree of 50,000 files, compared with "git status". For Git, this includes the start of the process.</summary>
public class StatusBenchmarks : IDisposable
{
    private const int DirectoryCount = 1000;
    private const int FilesPerDirectory = 50;

    private static readonly GitStatusOptions Options = new() { UpdatesIndex = false };

    private string _path = "";

    /// <summary>The number of files whose content must be compared, because only their date changed.</summary>
    [Params(0, 50_000)]
    public int TouchedFiles { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _path = Directory.CreateTempSubdirectory("gitenginesharp-").FullName;
        for (var i = 0; i < DirectoryCount; i++)
        {
            var directory = Path.Join(_path, $"group{i % 20}", $"directory{i}");
            Directory.CreateDirectory(directory);
            for (var j = 0; j < FilesPerDirectory; j++)
            {
                File.WriteAllText(Path.Join(directory, $"file{j}.txt"), string.Join('\n', Enumerable.Range(i + j, 200)));
            }
        }

        File.WriteAllText(Path.Join(_path, ".gitignore"), "*.log\nbin/\nobj/\n");
        SetDates(new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc), int.MaxValue);
        RunGit("init", "-q");
        RunGit("add", ".");
        RunGit("-c", "user.name=a", "-c", "user.email=a@example.com", "commit", "-q", "-m", "1");
        SetDates(new DateTime(2021, 1, 1, 0, 0, 0, DateTimeKind.Utc), TouchedFiles);
    }

    [Benchmark(Baseline = true)]
    public void Git() => RunGit("--no-optional-locks", "status", "--porcelain=v2", "--branch", "--no-renames");

    [Benchmark]
    public int Library()
    {
        var repository = DiskRepository.Open(_path, new GitRepositoryOptions(), RepositoryEnvironment.Read(Environment.GetEnvironmentVariable));
        using var objects = new DiskObjectStore(
            repository.Location.CommonDirectory, repository.Format.HashAlgorithm, DiskObjectOptions.Read(repository.Configuration), PackLimits.Default);
        var status = new StatusReader(repository, objects, new DiskReferenceStore(repository)).Read(Options, CancellationToken.None);
        return status.IsClean ? 0 : throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"{status.Entries.Count} changes"));
    }

    [GlobalCleanup]
    public void Dispose()
    {
        if (_path.Length > 0)
        {
            foreach (var file in new DirectoryInfo(_path).EnumerateFiles("*", SearchOption.AllDirectories).Where(f => f.IsReadOnly))
            {
                file.IsReadOnly = false;
            }

            Directory.Delete(_path, recursive: true);
            _path = "";
        }

        GC.SuppressFinalize(this);
    }

    private void SetDates(DateTime date, int count)
    {
        foreach (var file in Directory.EnumerateFiles(_path, "*.txt", SearchOption.AllDirectories).Take(count))
        {
            File.SetLastWriteTimeUtc(file, date);
        }
    }

    private void RunGit(params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo("git", arguments) { WorkingDirectory = _path, RedirectStandardOutput = true })!;
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"git {arguments[0]} failed.");
        }
    }
}
