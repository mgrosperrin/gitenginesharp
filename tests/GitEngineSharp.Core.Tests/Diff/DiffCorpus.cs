using System.Buffers;
using System.Globalization;
using System.Text;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.Diff;

/// <summary>Pairs of contents given to the official Git, all at once to launch it only a few times.</summary>
internal sealed class DiffCorpus : IDisposable
{
    private readonly TestRepository _repository = new();

    /// <inheritdoc cref="TestRepository.ComparesMovedLines"/>
    public bool ComparesMovedLines => _repository.ComparesMovedLines;
    private readonly IReadOnlyList<(byte[] Old, byte[] New)> _pairs;

    public DiffCorpus(IReadOnlyList<(byte[] Old, byte[] New)> pairs)
    {
        _pairs = pairs;
        WriteFiles(p => p.Old);
        _repository.Git("add", ".");
    }

    public static byte[] Latin1(string text) => Encoding.Latin1.GetBytes(text);

    public static string GetHunks(GitTextDiff diff, int contextLines = 3)
    {
        var output = new ArrayBufferWriter<byte>();
        diff.WriteHunks(output, contextLines, TestContext.Current.CancellationToken);
        return Encoding.Latin1.GetString(output.WrittenSpan);
    }

    /// <summary>Returns the hunks that Git writes for each pair, without the name of the function at the end of their header.</summary>
    public string[] GetHunksFromGit(params string[] options)
    {
        WriteFiles(p => p.New);
        var hunks = Enumerable.Repeat("", _pairs.Count).ToArray();
        var output = Encoding.Latin1.GetString(_repository.Run([], ["diff", "--no-ext-diff", "--no-color", .. options]));
        foreach (var file in ("\n" + output).Split("\ndiff --git a/").Skip(1))
        {
            var start = file.IndexOf("\n@@ ", StringComparison.Ordinal);
            if (start >= 0)
            {
                var lines = file[(start + 1)..].TrimEnd('\n').Split('\n')
                    .Select(line => line.StartsWith("@@ ", StringComparison.Ordinal)
                        ? line[..(line.IndexOf(" @@", StringComparison.Ordinal) + 3)]
                        : line);
                hunks[int.Parse(file[..file.IndexOf(' ', StringComparison.Ordinal)], CultureInfo.InvariantCulture)] =
                    string.Join('\n', lines) + "\n";
            }
        }

        return hunks;
    }

    /// <summary>Applies a patch made of the hunks of each pair to the old contents, and returns what "git apply" writes.</summary>
    public byte[][] Apply(IReadOnlyList<string> hunks, params string[] options)
    {
        WriteFiles(p => p.Old);
        var patch = new StringBuilder();
        for (var i = 0; i < hunks.Count; i++)
        {
            if (hunks[i].Length > 0)
            {
                patch.Append(CultureInfo.InvariantCulture, $"diff --git a/{i} b/{i}\n--- a/{i}\n+++ b/{i}\n{hunks[i]}");
            }
        }

        _repository.Run(Latin1(patch.ToString()), ["apply", "--whitespace=nowarn", .. options]);
        return [.. _pairs.Select((_, i) => File.ReadAllBytes(GetPath(i)))];
    }

    public void Dispose() => _repository.Dispose();

    private void WriteFiles(Func<(byte[] Old, byte[] New), byte[]> select)
    {
        for (var i = 0; i < _pairs.Count; i++)
        {
            File.WriteAllBytes(GetPath(i), select(_pairs[i]));
        }
    }

    private string GetPath(int index) => Path.Combine(_repository.Path, index.ToString(CultureInfo.InvariantCulture));
}
