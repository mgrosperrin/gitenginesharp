using System.Buffers;
using System.Globalization;
using System.Text;
using GitEngineSharp.Core.Tests.Diff;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.Merging;

/// <summary>Contents merged by the official Git.</summary>
internal sealed class MergeOracle(IReadOnlyList<(byte[] Base, byte[] Ours, byte[] Theirs)> cases) : IDisposable
{
    private readonly TestRepository _repository = new();

    /// <inheritdoc cref="TestRepository.ComparesMovedLines"/>
    public bool ComparesMovedLines => _repository.ComparesMovedLines;

    /// <summary>The markers that give the same labels as this class gives to Git.</summary>
    public static GitConflictMarkers Markers { get; } = new() { OursLabel = "ours", BaseLabel = "base", TheirsLabel = "theirs" };

    public static string Write(Action<IBufferWriter<byte>> write)
    {
        var output = new ArrayBufferWriter<byte>();
        write(output);
        return Encoding.Latin1.GetString(output.WrittenSpan);
    }

    /// <summary>Launches "git merge-file" for each case. Its exit code is null if the contents cannot be merged.</summary>
    public (int? Conflicts, string Content)[] MergeFiles(params string[] options)
    {
        var results = new (int?, string)[cases.Count];
        Parallel.For(0, cases.Count, new ParallelOptions { MaxDegreeOfParallelism = 2 }, i =>
        {
            var name = Guid.NewGuid().ToString();
            var (@base, ours, theirs) = cases[i];
            Write($"{name}.base", @base);
            Write($"{name}.ours", ours);
            Write($"{name}.theirs", theirs);

            using var process = _repository.StartProcess(
                ["merge-file", "-p", "-q", "-L", "ours", "-L", "base", "-L", "theirs", .. options, $"{name}.ours", $"{name}.base", $"{name}.theirs"]);
            process.StandardInput.Close();

            // Nothing here waits for the thread pool, which this loop occupies. Git writes at most one line of error.
            using var output = new MemoryStream();
            process.StandardOutput.BaseStream.CopyTo(output);
            process.WaitForExit();
            results[i] = (process.ExitCode is >= 0 and < 128 ? process.ExitCode : null, Encoding.Latin1.GetString(output.ToArray()));
        });
        return results;

        void Write(string name, byte[] content) => File.WriteAllBytes(Path.Combine(_repository.Path, name), content);
    }

    /// <summary>
    /// Merges all the cases at once, each one as a file of two branches named "ours" and "theirs". Git does not look at the
    /// lines of a file if only one side changed it, or if both have the same content. Contents are not compared with
    /// the same algorithm as by "git merge-file": repeated lines can give another result.
    /// </summary>
    public (string BaseLabel, string[] Contents) MergeBranches(string style, params string[] strategyOptions)
    {
        var @base = Commit(c => c.Base);
        _repository.Git("branch", "-f", "ours", Commit(c => c.Ours, "-p", @base));
        _repository.Git("branch", "-f", "theirs", Commit(c => c.Theirs, "-p", @base));

        string[] options = [.. strategyOptions.SelectMany(o => new[] { "-X", o })];
        using var process = _repository.StartProcess(
            ["-c", $"merge.conflictStyle={style}", "merge-tree", "--write-tree", .. options, "ours", "theirs"]);
        process.StandardInput.Close();
        var error = process.StandardError.ReadToEndAsync();
        var tree = process.StandardOutput.ReadToEnd().Split('\n')[0];
        process.WaitForExit();
        if (process.ExitCode is not (0 or 1))
        {
            throw new InvalidOperationException(error.Result);
        }

        // Every content is followed by a line feed, and preceded by a line that ends with its size.
        var output = _repository.Run(
            Encoding.ASCII.GetBytes(string.Concat(cases.Select((_, i) => $"{tree}:{i}\n"))), "cat-file", "--batch").AsSpan();
        var contents = new string[cases.Count];
        for (var i = 0; i < contents.Length; i++)
        {
            var headerEnd = output.IndexOf((byte)'\n');
            var header = Encoding.ASCII.GetString(output[..headerEnd]);
            var length = int.Parse(header[(header.LastIndexOf(' ') + 1)..], CultureInfo.InvariantCulture);
            contents[i] = Encoding.Latin1.GetString(output.Slice(headerEnd + 1, length));
            output = output[(headerEnd + length + 2)..];
        }

        return (_repository.Git("rev-parse", "--short", @base), contents);
    }

    public void Dispose() => _repository.Dispose();

    private string Commit(Func<(byte[] Base, byte[] Ours, byte[] Theirs), byte[]> select, params string[] options)
    {
        for (var i = 0; i < cases.Count; i++)
        {
            File.WriteAllBytes(Path.Combine(_repository.Path, i.ToString(CultureInfo.InvariantCulture)), select(cases[i]));
        }

        _repository.Git("add", ".");
        return _repository.Git(["commit-tree", "-m", "m", .. options, _repository.Git("write-tree")]);
    }
}
