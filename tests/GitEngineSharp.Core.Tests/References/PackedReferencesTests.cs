using System.Diagnostics;
using System.Text;
using GitEngineSharp.References;

namespace GitEngineSharp.Core.Tests.References;

public sealed class PackedReferencesTests : IDisposable
{
    private const string A = "1111111111111111111111111111111111111111";
    private const string B = "2222222222222222222222222222222222222222";

    private readonly ReferenceSample _sample = new();

    [Theory]
    [InlineData("")]
    [InlineData("# pack-refs with: peeled fully-peeled sorted \n")]
    [InlineData("# pack-refs with: peeled \n")]
    [InlineData("# pack-refs with:\n")]
    public void Order_is_checked_whatever_the_header_says(string header)
    {
        var text = $"{header}{A} refs/tags/z\n^{B}\n{B} refs/heads/a-b\n{A} refs/heads/a/b\n{B} refs/heads/a\n";
        var references = Parse(text);
        Assert.Equal(["refs/heads/a", "refs/heads/a-b", "refs/heads/a/b", "refs/tags/z"], references.List(default).Select(r => r.Name.ToString()));
        Assert.Equal(["refs/heads/a", "refs/heads/a-b", "refs/heads/a/b"], references.List("refs/heads/a").Select(r => r.Name.ToString()));
        Assert.Equal(ObjectId.Parse(B), references.Find("refs/heads/a"));
        Assert.Null(references.Find("refs/heads/a/"));
        Assert.Null(references.Find("refs/zzz"));
        Assert.True(references.HasDirectory("refs/heads/a"));
        Assert.False(references.HasDirectory("refs/heads/a-b"));

        using var output = new MemoryStream();
        references.WriteWithout(["refs/heads/a", "refs/tags/z", "refs/none"], output);
        Assert.Equal($"{header}{B} refs/heads/a-b\n{A} refs/heads/a/b\n", Encoding.UTF8.GetString(output.ToArray()));
    }

    [Theory]
    [InlineData("x")]
    [InlineData("\n")]
    [InlineData("# comment\n")]
    [InlineData("# pack-refs with: sorted")]
    [InlineData(A)]
    [InlineData(A + "\n")]
    [InlineData(A + " \n")]
    [InlineData(A + " refs/heads/a")]
    [InlineData(A + "\trefs/heads/a\n")]
    [InlineData(A + "0 refs/heads/a\n")]
    [InlineData("^" + A + "\n")]
    [InlineData(A + " refs/heads/a\n^" + B)]
    [InlineData(A + " refs/heads/a\n^" + B + "\n^" + B + "\n")]
    [InlineData(A + " refs/heads/a\n^222\n")]
    [InlineData(A + " refs/heads/a\n\n")]
    [InlineData(A + " refs/heads/a\n" + B + " refs/heads/a\n")]
    [InlineData(A + " refs/heads/a\n# pack-refs with: \n")]
    public void Invalid_file_is_refused(string text) => Assert.Throws<GitInvalidDataException>(() => Parse(text));

    [Theory]
    [InlineData("../../config")]
    [InlineData("refs/../../x")]
    [InlineData("refs/heads//a")]
    [InlineData("/etc/passwd")]
    [InlineData("HEAD")]
    [InlineData("refs/heads/a:b")]
    [InlineData("refs/heads/x.lock")]
    [InlineData(" refs/heads/a")]
    public void Hostile_name_is_not_ignored_silently(string name)
    {
        _sample.Write("packed-refs", $"{A} {name}\n");
        Assert.Throws<GitInvalidDataException>(() => _sample.Store.List(default));
        Assert.Equal(name == "HEAD" ? _sample.Ids[2] : null, _sample.Store.Find(name)?.TargetId);
        Assert.NotNull(_sample.Store.Find("refs/heads/main"));
    }

    [Fact]
    public void Random_content_never_causes_another_error()
    {
        var random = new Random(1);
        var valid = Encoding.UTF8.GetBytes($"# pack-refs with: sorted \n{A} refs/heads/a\n^{B}\n{B} refs/heads/b\n");
        for (var i = 0; i < 20_000; i++)
        {
            var bytes = valid.ToArray();
            for (var change = random.Next(1, 4); change > 0; change--)
            {
                bytes[random.Next(bytes.Length)] = (byte)(random.Next(3) == 0 ? "\n^# "[random.Next(4)] : random.Next(256));
            }

            try
            {
                _ = new PackedReferences(bytes.AsMemory(0, random.Next(bytes.Length + 1)), GitHashAlgorithm.Sha1).List(default).Count();
            }
            catch (GitInvalidDataException)
            {
                // Expected.
            }
        }
    }

    [Fact]
    public void Many_references_are_read_quickly()
    {
        var text = new StringBuilder("# pack-refs with: peeled fully-peeled sorted \n");
        for (var i = 0; i < 100_000; i++)
        {
            text.Append(null, $"{A} refs/tags/v{i:D6}\n");
        }

        _sample.Write("packed-refs", text.ToString());
        var watch = Stopwatch.StartNew();
        Assert.Equal(100_002, _sample.Store.List(default).Count);
        for (var i = 0; i < 100; i++)
        {
            Assert.NotNull(_sample.Store.Find($"refs/tags/v{i:D6}"));
        }

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), watch.Elapsed.ToString());
    }

    [Fact]
    public void Changes_are_seen_even_with_the_same_length_and_date()
    {
        var path = Path.Join(_sample.GitDirectory, "packed-refs");
        var date = DateTime.UtcNow;
        foreach (var id in new[] { A, B, A })
        {
            File.WriteAllText(path, $"{id} refs/tags/t\n");
            File.SetLastWriteTimeUtc(path, date);
            Assert.Equal(id, _sample.Store.Find("refs/tags/t")!.TargetId.ToString());
        }

        // Once the date is old enough, the file is not read again.
        File.SetLastWriteTimeUtc(path, date.AddHours(-1));
        var content = _sample.Store.Packed.Read();
        Assert.Same(content, _sample.Store.Packed.Read());
        File.SetLastWriteTimeUtc(path, date.AddHours(-2));
        Assert.NotSame(content, _sample.Store.Packed.Read());
        File.Delete(path);
        Assert.Null(_sample.Store.Find("refs/tags/t"));
    }

    public void Dispose() => _sample.Dispose();

    private static PackedReferences Parse(string text) => new(Encoding.UTF8.GetBytes(text), GitHashAlgorithm.Sha1);
}
