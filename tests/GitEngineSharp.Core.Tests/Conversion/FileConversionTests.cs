using System.Text;
using GitEngineSharp.Attributes;
using GitEngineSharp.Configuration;
using GitEngineSharp.Conversion;
using GitEngineSharp.Features;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.Conversion;

public sealed class FileConversionTests : IDisposable
{
    private static readonly string[] AttributeLines =
    [
        "", "text", "-text", "text=auto", "eol=lf", "eol=crlf", "text eol=lf", "text eol=crlf", "text=auto eol=lf", "text=auto eol=crlf",
        "-text eol=crlf", "crlf", "-crlf", "crlf=input", "crlf=auto", "text=input", "text=auto crlf", "text=other", "text=other eol=crlf", "eol=other",
        "crlf=input eol=crlf", "ident", "text ident", "text=auto ident", "eol=crlf ident", "binary", "binary eol=lf", "text=auto -eol", "ident=x",
        "eol=crlf working-tree-encoding=UTF-16LE-BOM", "text ident working-tree-encoding=UTF-16LE", "working-tree-encoding=utf8 text",
        "-working-tree-encoding text", "working-tree-encoding= eol=crlf", "filter=undefined text", "text=auto working-tree-encoding=UTF-32BE",
    ];

    private readonly TestRepository _git = new();
    private readonly List<string> _warnings = [];

    public void Dispose() => _git.Dispose();

    [Theory]
    [InlineData("core.bigFileThreshold=100")]
    [InlineData("core.autocrlf=true")]
    [InlineData("core.autocrlf=input", "core.eol=crlf")]
    [InlineData("core.eol=crlf", "core.safecrlf=warn")]
    [InlineData("core.eol=LF", "core.safecrlf=false")]
    [InlineData("core.autocrlf=true", "core.eol=lf", "core.bigFileThreshold=1")]
    [InlineData("core.autocrlf=1", "core.eol=native")]
    public void Files_are_converted_like_Git(params string[] configuration)
    {
        var random = new Random(configuration.Length + configuration[0].Length);
        var converter = CreateConverter(configuration);
        string[] options = [.. configuration.SelectMany(c => new[] { "-c", c })];
        var contents = CreateContents(random);
        var ids = StoreContents(contents);

        // Each file has its own attributes, its own content and its own content in the index.
        const int Count = 500;
        var files = Enumerable.Range(0, Count).Select(i => (
            Name: $"f{i}",
            Attributes: AttributeLines[random.Next(AttributeLines.Length)],
            Content: random.Next(contents.Count),
            Indexed: random.Next(contents.Count + 5))).ToList();
        File.WriteAllText(Path.Join(_git.Path, ".gitattributes"), ".gitattributes -text\n" + string.Concat(files.Select(f => $"{f.Name} {f.Attributes}\n")));
        var conversions = files.ToDictionary(f => f.Name, f => converter(f.Name));

        // Checkout.
        SetIndex(files.Select(f => (f.Name, ids[f.Content])));
        var output = Path.Join(_git.Path, ".git", "out");
        _git.Git([.. options, "checkout-index", "-a", "-f", "--prefix=.git/out/"]);
        foreach (var file in files)
        {
            var conversion = conversions[file.Name];
            var actual = conversion.ToWorkingTree(contents[file.Content], ids[file.Content], _warnings.Add);
            AssertSame(File.ReadAllBytes(Path.Join(output, file.Name)), actual, file);
            if (!conversion.IsChangedByCheckout)
            {
                AssertSame(contents[file.Content], actual, file);
            }
        }

        // Add. Git stops at the first content that is not valid in its encoding: it is first converted from UTF-8.
        _warnings.Clear();
        foreach (var file in files)
        {
            var content = file.Attributes.Contains("=UTF", StringComparison.Ordinal)
                ? File.ReadAllBytes(Path.Join(output, file.Name))
                : contents[file.Content];
            File.WriteAllBytes(Path.Join(_git.Path, file.Name), content);
        }

        SetIndex(files.Where(f => f.Indexed < contents.Count).Select(f => (f.Name, ids[f.Indexed])));
        var error = RunAndReadErrors([.. options, "add", "."]);
        var added = ReadIndex();
        foreach (var file in files)
        {
            var content = File.ReadAllBytes(Path.Join(_git.Path, file.Name));
            if (!OperatingSystem.IsLinux() && content.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE, 0xFF, 0xFE]))
            {
                // The "iconv" library of other systems also removes the second mark, which is a part of the text.
                continue;
            }

            var actual = conversions[file.Name].ToRepository(
                content, isStored: true, () => file.Indexed < contents.Count ? contents[file.Indexed] : null, _warnings.Add);
            Assert.True(added[file.Name] == GitBlob.Create(actual).Id.ToString(), $"{file}: {Encoding.Latin1.GetString(content)}");
            if (!conversions[file.Name].IsChangedByAdd)
            {
                AssertSame(content, actual, file);
            }
        }

        Assert.Equal(GetWarnedFiles(error), GetWarnedFiles(string.Join('\n', _warnings)));
        CompareLineEndings(files.Select(f => f.Name), conversions);
    }

    [Theory]
    [InlineData("text", "a\r\nb\r\n", "core.eol=lf")]
    [InlineData("text", "a\nb\r\n", "core.eol=lf")]
    [InlineData("text", "a\nb\n", "core.eol=lf")]
    [InlineData("text", "a\nb\n", "core.eol=crlf")]
    [InlineData("text", "a\r\nb\r\n", "core.eol=crlf")]
    [InlineData("text=auto", "a\nb\n", "core.autocrlf=true")]
    [InlineData("text=auto", "a\nb\0\n", "core.autocrlf=true")]
    [InlineData("text=auto", "a\r\n", "core.autocrlf=input")]
    [InlineData("-text", "a\r\n", "core.autocrlf=input")]
    public void Irreversible_conversion_is_refused_like_Git(string attributes, string content, string configuration)
    {
        File.WriteAllText(Path.Join(_git.Path, ".gitattributes"), $"f {attributes}");
        File.WriteAllText(Path.Join(_git.Path, "f"), content);
        var isRefused = _git.TryRun("-c", configuration, "-c", "core.safecrlf=true", "add", "f").ExitCode != 0;
        var conversion = CreateConverter(configuration, "core.safecrlf=true")("f");
        var bytes = Encoding.UTF8.GetBytes(content);

        if (isRefused)
        {
            var error = Assert.Throws<GitException>(() => conversion.ToRepository(bytes, isStored: true, null, _warnings.Add));
            Assert.Contains("core.safecrlf", error.Message, StringComparison.Ordinal);
        }
        else
        {
            conversion.ToRepository(bytes, isStored: true, null, _warnings.Add);
        }

        // A comparison never fails.
        conversion.ToRepository(bytes, isStored: false, null, _warnings.Add);
        Assert.Empty(_warnings);
    }

    [Fact]
    public void Encoding_needs_a_name()
    {
        File.WriteAllText(Path.Join(_git.Path, ".gitattributes"), "f working-tree-encoding");
        File.WriteAllText(Path.Join(_git.Path, "f"), "x");

        Assert.NotEqual(0, _git.TryRun("add", "f").ExitCode);
        Assert.Throws<GitInvalidDataException>(() => CreateConverter()("f"));
    }

    [Fact]
    public void Encoding_that_is_not_available_is_an_error_in_both_directions()
    {
        File.WriteAllText(Path.Join(_git.Path, ".gitattributes"), "f working-tree-encoding=SHIFT-JIS\ng working-tree-encoding=UTF-16BE-BOM");
        var options = new GitRepositoryOptions { ExternalFilters = GitUnsupportedFeatureBehavior.Ignore, Lfs = GitUnsupportedFeatureBehavior.Ignore };
        var conversion = CreateConverter(options)("f");

        Assert.Equal((false, false), GetSupport(conversion, options));
        var error = Assert.Throws<GitFeatureNotSupportedException>(() => conversion.ToRepository(new byte[1], true, null, _warnings.Add));
        Assert.Equal(GitFeature.WorkingTreeEncoding, error.Feature);
        Assert.Contains("'working-tree-encoding=SHIFT-JIS' of 'f'", error.Message, StringComparison.Ordinal);
        Assert.Throws<GitFeatureNotSupportedException>(() => conversion.ToWorkingTree(new byte[1], default, _warnings.Add));

        // Git cannot add these files either.
        Assert.Equal((false, true), GetSupport(CreateConverter(options)("g"), options));
        File.WriteAllBytes(Path.Join(_git.Path, "g"), [0xFE, 0xFF, 0, (byte)'a']);
        Assert.NotEqual(0, _git.TryRun("add", "g").ExitCode);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, true, "clean=")]
    [InlineData(false, true, "clean=tr a b")]
    [InlineData(true, false, "smudge=tr a b")]
    [InlineData(false, false, "clean=tr a b", "smudge=tr a b")]
    [InlineData(false, false, "process=x")]
    [InlineData(true, true, "process=", "clean=tr a b", "smudge=tr a b")]
    [InlineData(false, false, "required=true")]
    [InlineData(true, true, "required=false", "other=x")]
    public void Filter_matters_only_if_it_is_defined(bool isAddSupported, bool isCheckoutSupported, params string[] definition)
    {
        var configuration = definition.Select(d => $"filter.foo.{d}").ToArray();
        File.WriteAllText(Path.Join(_git.Path, ".gitattributes"), "f filter=foo");
        var content = "a\n"u8.ToArray();
        File.WriteAllBytes(Path.Join(_git.Path, "f"), content);

        var error = new GitRepositoryOptions();
        var conversion = CreateConverter(error, configuration)("f");
        Assert.Equal((isAddSupported, isCheckoutSupported), GetSupport(conversion, error));
        if (isAddSupported)
        {
            // Git does not change the file.
            _git.Git([.. configuration.SelectMany(c => new[] { "-c", c }), "add", "f"]);
            Assert.Equal(GitBlob.Create(content).Id.ToString(), ReadIndex()["f"]);
            Assert.Equal(content, conversion.ToRepository(content, true, null, _warnings.Add));
        }
        else
        {
            Assert.Equal(
                GitFeature.ExternalFilter,
                Assert.Throws<GitFeatureNotSupportedException>(() => conversion.ToRepository(content, true, null, _warnings.Add)).Feature);
        }

        var ignore = new GitRepositoryOptions { ExternalFilters = GitUnsupportedFeatureBehavior.Ignore };
        conversion = CreateConverter(ignore, configuration)("f");
        Assert.Equal((true, true), GetSupport(conversion, ignore));
        Assert.Equal(content, conversion.ToRepository(content, true, null, _warnings.Add));
        Assert.Equal(content, conversion.ToWorkingTree(content, GitBlob.Create(content).Id, _warnings.Add));
    }

    [Theory]
    [InlineData]
    [InlineData("filter.lfs.required=true", "filter.lfs.clean=git-lfs clean -- %f", "filter.lfs.smudge=git-lfs smudge -- %f", "filter.lfs.process=git-lfs filter-process")]
    public void File_of_Git_LFS_is_an_error_or_stays_a_pointer(params string[] configuration)
    {
        File.WriteAllText(Path.Join(_git.Path, ".gitattributes"), "*.bin filter=lfs diff=lfs merge=lfs -text");
        var pointer = "version https://git-lfs.github.com/spec/v1\noid sha256:4d7a214614ab2935c943f9e0ff69d22eadbb8f32b1258daaa5e2ca24d17e2393\nsize 12345\n"u8
            .ToArray();
        var id = GitBlob.Create(pointer).Id;

        var error = new GitRepositoryOptions { ExternalFilters = GitUnsupportedFeatureBehavior.Ignore };
        var conversion = CreateConverter(error, configuration)("a.bin");
        Assert.Equal((false, false), GetSupport(conversion, error));
        Assert.Equal(
            GitFeature.Lfs, Assert.Throws<GitFeatureNotSupportedException>(() => conversion.ToWorkingTree(pointer, id, _warnings.Add)).Feature);
        Assert.Throws<GitFeatureNotSupportedException>(() => conversion.ToRepository(new byte[1], true, null, _warnings.Add));

        // What Git LFS would store without any change can be added.
        Assert.Equal(pointer, conversion.ToRepository(pointer, true, null, _warnings.Add));
        Assert.Empty(conversion.ToRepository(Array.Empty<byte>(), true, null, _warnings.Add).ToArray());

        var ignore = new GitRepositoryOptions { Lfs = GitUnsupportedFeatureBehavior.Ignore };
        conversion = CreateConverter(ignore, configuration)("a.bin");
        Assert.Equal((true, true), GetSupport(conversion, ignore));
        Assert.Equal(pointer, conversion.ToWorkingTree(pointer, id, _warnings.Add));
        Assert.Equal(new byte[1], conversion.ToRepository(new byte[1], true, null, _warnings.Add));
    }

    [Theory]
    [InlineData("$Id$")]
    [InlineData("$Id: x$ $Id:$ $Id: $ $Id:x$ $Id: x $ $Id:x $ $Id: x y $ $Id:x y$ $Id:  $ $Id:   $")]
    [InlineData("$Id$Id$Id:x$Id$ $$Id$$ $Id: \n$ $Id\n$ $Idx$ $id$ $I$Id$ $ Id$")]
    [InlineData("$Id: unfinished $Id: x\n $Id$ $Id")]
    [InlineData("$Id: unfinished")]
    [InlineData("$Id:")]
    [InlineData("$Id:$$Id: a\r$\r\n$Id: \0 $ $Id: \xe9 $")]
    public void Ident_is_replaced_like_Git(string content)
    {
        var bytes = Encoding.Latin1.GetBytes(content);
        File.WriteAllText(Path.Join(_git.Path, ".gitattributes"), "f ident -text");
        var conversion = CreateConverter()("f");
        var id = ObjectId.Parse(_git.GitWithInput(bytes, "hash-object", "-w", "--stdin"));

        Assert.Equal(_git.Run([], "cat-file", "--filters", "--path=f", $"{id}"), conversion.ToWorkingTree(bytes, id, _warnings.Add));
        var added = _git.GitWithInput(bytes, "hash-object", "-w", "--stdin", "--path=f");
        Assert.Equal(_git.Run([], "cat-file", "blob", added), conversion.ToRepository(bytes, true, null, _warnings.Add));
    }

    private static List<byte[]> CreateContents(Random random)
    {
        string[] fixedContents =
        [
            "", "a", "\n", "\r\n", "\r", "a\nb\n", "a\r\nb\r\n", "a\r\nb\n", "a\nb\r\n", "a\rb\n", "a\r\r\nb\n", "a\r\r\n", "a\n\r\n", "a\r\nb\r", "a\0\n", "a\0\r\n",
            "\x1a", "a\n\x1a", "\x01\r\n", "\x01\n", "\x7f\n", "\e[1m\b\t\f\n", new string('x', 127) + "\x01\r\n", new string('x', 128) + "\x01\r\n",
            new string('x', 128) + "\x01\x01\n", new string('x', 256) + "\x01\x01\n\x1a", "$Id$\n", "$Id: x$\r\n$Id$\r\n", "\u00e9\r\n", "\u00e9\n\U0001F600", "\uFEFFa\r\n",
            string.Concat(Enumerable.Repeat("line\n", 30_000)), string.Concat(Enumerable.Repeat("line\r\n", 30_000)),
        ];
        string[] pieces = ["a", "\r", "\n", "\r\n", "\r\n", "\n", "$Id$", "$Id: a $", "\0", "\x01", new string('b', 200), "\u00e9", "\t"];
        var randomContents = Enumerable.Range(0, 30).Select(
            i => string.Concat(Enumerable.Range(0, random.Next(1, 12)).Select(_ => pieces[random.Next(pieces.Length)])));
        return [.. fixedContents.Concat(randomContents).Distinct().Select(Encoding.UTF8.GetBytes)];
    }

    /// <summary>Writes contents to the repository, without any conversion.</summary>
    private List<ObjectId> StoreContents(List<byte[]> contents)
    {
        var directory = Directory.CreateDirectory(Path.Join(_git.Root, "contents")).FullName;
        var paths = new StringBuilder();
        for (var i = 0; i < contents.Count; i++)
        {
            File.WriteAllBytes(Path.Join(directory, $"{i}"), contents[i]);
            paths.Append(directory.Replace('\\', '/')).Append('/').Append(i).Append('\n');
        }

        var ids = _git.GitWithInput(Encoding.UTF8.GetBytes(paths.ToString()), "hash-object", "-w", "--no-filters", "--stdin-paths");
        return [.. ids.Split('\n').Select(id => ObjectId.Parse(id))];
    }

    private void SetIndex(IEnumerable<(string Name, ObjectId Id)> files)
    {
        _git.Git("read-tree", "--empty");
        _git.GitWithInput(Encoding.UTF8.GetBytes(string.Concat(files.Select(f => $"100644 {f.Id}\t{f.Name}\n"))), "update-index", "--index-info");
    }

    private Dictionary<string, string> ReadIndex() =>
        _git.Git("ls-files", "-s").Split('\n').Select(line => line.Split(' ', '\t')).ToDictionary(f => f[3], f => f[1]);

    /// <summary>Compares what "git ls-files --eol" shows: the line endings in the index and in the working tree, and the attributes.</summary>
    private void CompareLineEndings(IEnumerable<string> names, Dictionary<string, FileConversion> conversions)
    {
        var expected = _git.Git("ls-files", "--eol").Split('\n').Select(line => line.Split('\t')).ToDictionary(f => f[1], f => f[0]);
        foreach (var name in names)
        {
            var working = File.ReadAllBytes(Path.Join(_git.Path, name));
            var fields = expected[name].Split([' '], 3, StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal($"w/{Describe(working)}", fields[1]);
            var rule = conversions[name].TextRule switch
            {
                TextRule.Unspecified => "",
                TextRule.Binary => "-text",
                TextRule.Text => "text",
                TextRule.TextLf => "text eol=lf",
                TextRule.TextCrlf => "text eol=crlf",
                TextRule.Auto => "text=auto",
                TextRule.AutoLf => "text=auto eol=lf",
                _ => "text=auto eol=crlf",
            };
            Assert.Equal($"attr/{rule}", fields[2].Trim());
        }

        static string Describe(byte[] content) => TextStatistics.Measure(content) switch
        {
            { IsBinary: true } => "-text",
            { CrlfCount: > 0, LfCount: > 0 } => "mixed",
            { CrlfCount: > 0 } => "crlf",
            { LfCount: > 0 } => "lf",
            _ => "none",
        };
    }

    private static List<string> GetWarnedFiles(string text) =>
    [
        .. text.Split('\n')
            .Where(line => line.Contains("replaced by", StringComparison.Ordinal))
            .Select(line => $"{line.Split('\'')[1]} {(line.Contains("CRLF will be replaced", StringComparison.Ordinal) || line.Contains("CRLF would be", StringComparison.Ordinal) ? "to LF" : "to CRLF")}")
            .Order(StringComparer.Ordinal),
    ];

    private string RunAndReadErrors(string[] arguments)
    {
        using var process = _git.StartProcess(arguments);
        process.StandardInput.Close();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, error);
        return error;
    }

    private static (bool Add, bool Checkout) GetSupport(FileConversion conversion, GitRepositoryOptions options)
    {
        var add = new OperationSupport(options);
        conversion.CheckAdd(add, isLfsContent: false);
        var checkout = new OperationSupport(options);
        conversion.CheckCheckout(checkout);
        return (add.IsSupported, checkout.IsSupported);
    }

    private static void AssertSame(ReadOnlyMemory<byte> expected, ReadOnlyMemory<byte> actual, object file) =>
        Assert.True(
            expected.Span.SequenceEqual(actual.Span),
            $"{file}: {Encoding.Latin1.GetString(expected.Span[..Math.Min(expected.Length, 200)])} / {Encoding.Latin1.GetString(actual.Span[..Math.Min(actual.Length, 200)])}");

    private Func<string, FileConversion> CreateConverter(params string[] configuration) => CreateConverter(new GitRepositoryOptions(), configuration);

    private Func<string, FileConversion> CreateConverter(GitRepositoryOptions options, params string[] configuration)
    {
        var directory = Path.Join(_git.Path, ".git");
        var values = new GitConfiguration(new ConfigurationSources
        {
            GitDirectory = directory,
            CommonDirectory = directory,
            EnvironmentValues = [.. configuration.Select(c => c.Split('=', 2)).Select(c => KeyValuePair.Create(c[0], c[1]))],
        });
        var settings = ConversionSettings.Read(values);
        AttributeReader? reader = null;
        return name =>
        {
            reader ??= new AttributeReader(path => AttributeSources.ReadFile(Path.Join(_git.Path, path.ToString()), followsLinks: false));
            return new FileConversion(name, reader.Get(name), values, settings, options);
        };
    }
}
