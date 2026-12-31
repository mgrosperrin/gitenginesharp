using System.Text;
using GitEngineSharp.Conversion;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.Conversion;

public sealed class WorkingTreeEncodingTests : IDisposable
{
    private static readonly string[] UnicodeNames =
        ["UTF-16", "utf16", "UTF-16LE", "UTF-16BE", "UTF-16LE-BOM", "utf16be-bom", "UTF-32", "UTF-32LE", "utf-32be"];

    private static readonly string[] CodePageNames =
    [
        "ASCII", "us-ascii", "latin1", "ISO-8859-1", "ISO-8859-2", "ISO-8859-3", "ISO-8859-4", "ISO-8859-5", "ISO-8859-6", "ISO-8859-9", "ISO-8859-13",
        "ISO8859-15", "KOI8-R", "IBM437", "CP737", "CP775", "CP850", "CP852", "CP855", "CP857", "CP858", "CP860", "CP861", "CP862", "CP863", "CP865",
        "CP866", "CP869", "CP874", "CP1250", "WINDOWS-1251", "cp1252", "CP1253", "CP1254", "CP1256", "CP1257", "CP932", "GBK", "CP936", "CP949",
        "IBM775", "ibm874", "WINDOWS-874", "WINDOWS-936", "windows-1257",
    ];

    // The library that Git uses to convert contents depends on the system. Rare cases are only compared with the one of Linux.
    private static readonly bool HasReferenceTables = OperatingSystem.IsLinux();

    private readonly TestRepository _git = new();

    public void Dispose() => _git.Dispose();

    [Fact]
    public void Contents_are_read_like_Git()
    {
        var random = new Random(5);
        var cases = new List<(string Name, byte[] Content)>();
        foreach (var name in UnicodeNames)
        {
            // Git cannot read UTF-16BE-BOM.
            var encoding = WorkingTreeEncoding.Find(name)!;
            if (!encoding.CanRead)
            {
                continue;
            }

            var is32 = name.Contains("32", StringComparison.Ordinal);
            foreach (var isBigEndian in new[] { false, true })
            {
                Encoding writer = is32 ? new UTF32Encoding(isBigEndian, true) : new UnicodeEncoding(isBigEndian, true);
                foreach (var text in HasReferenceTables ? ["a", "é\r\n\U0001F600\0", "\uFEFFa", ""] : new[] { "a", "é\r\n\U0001F600\0", "" })
                {
                    cases.Add((name, [.. writer.GetPreamble(), .. writer.GetBytes(text)]));
                    if (HasReferenceTables || name != "UTF-16LE-BOM")
                    {
                        cases.Add((name, writer.GetBytes(text)));
                    }
                }
            }

            if (HasReferenceTables)
            {
                // Truncated characters and lone surrogates.
                cases.Add((name, [0xFF, 0xFE, 0, 0, (byte)'a']));
                cases.Add((name, [0xFF, 0xFE, 0, 0xD8, (byte)'a', 0]));
                cases.Add((name, [0, 0xDC, 0, 0]));
                cases.Add((name, [0, 0, 0xFE, 0xFF, 0, 0x11, 0, 0]));
            }
        }

        foreach (var name in CodePageNames)
        {
            cases.Add((name, "ascii\r\n~\\"u8.ToArray()));
            if (HasReferenceTables)
            {
                var isMultiByte = name is "CP932" or "GBK" or "CP936" or "CP949";
                for (var i = 0; i < (isMultiByte ? 100 : 128); i++)
                {
                    cases.Add((name, isMultiByte ? [(byte)random.Next(0x81, 0xE0), (byte)random.Next(0x40, 0xFF)] : [(byte)(128 + i)]));
                }
            }
        }

        // For a comparison, Git reports an invalid content, then leaves it as it is.
        var available = FindAvailable(cases.Select(c => c.Name));
        cases.RemoveAll(c => !available.Contains(c.Name));
        WriteAttributes(cases.Select(c => c.Name));
        for (var i = 0; i < cases.Count; i++)
        {
            File.WriteAllBytes(Path.Join(_git.Path, $"f{i}"), cases[i].Content);
        }

        var ids = Hash(cases.Count);
        for (var i = 0; i < cases.Count; i++)
        {
            var (name, content) = cases[i];
            ReadOnlyMemory<byte> actual;
            try
            {
                actual = content.Length == 0 ? content : WorkingTreeEncoding.Find(name)!.ToRepository(content);
            }
            catch (GitInvalidDataException)
            {
                if (!HasReferenceTables)
                {
                    // The "iconv" library of macOS accepts some invalid contents.
                    continue;
                }

                actual = content;
            }

            Assert.True(ids[i] == GitBlob.Create(actual).Id.ToString(), $"{name}: {Convert.ToHexString(content)} gives {Convert.ToHexString(actual.Span)}");
        }
    }

    [Fact]
    public void Contents_are_written_like_Git()
    {
        var texts = new List<string> { "a\r\n~\\", "\uFEFFa", "a\0\U0001F600é" };
        if (HasReferenceTables)
        {
            texts.AddRange(Enumerable.Range(0x80, 0x60).Select(c => $"{(char)c}"));
            texts.AddRange(["\u0100", "Ж", "\u20AC", "\u3042", "\u6F22", "\uAC00", "\uFF5E", "\u301C", "\u2550", "\uE000", "\uF8F0", "\u2013", "α"]);
        }

        var random = new Random(3);
        var large = string.Concat(Enumerable.Range(0, 70_000).Select(i => random.Next(4) == 0 ? "\U0001F600" : "x"));
        var available = FindAvailable([.. UnicodeNames, .. CodePageNames]);
        var cases = UnicodeNames.SelectMany(n => texts.Append(large).Select(t => (Name: n, Text: t)))
            .Concat(CodePageNames.SelectMany(n => texts.Take(HasReferenceTables ? texts.Count : 1).Select(t => (Name: n, Text: t))))
            .Where(c => available.Contains(c.Name))
            .ToList();
        WriteAttributes(cases.Select(c => c.Name));
        var ids = new Dictionary<string, string>();
        foreach (var text in texts.Append(large))
        {
            ids[text] = _git.GitWithInput(Encoding.UTF8.GetBytes(text), "hash-object", "-w", "--stdin");
        }

        _git.GitWithInput(Encoding.UTF8.GetBytes(string.Concat(cases.Select((c, i) => $"100644 {ids[c.Text]}\tf{i}\n"))), "update-index", "--index-info");
        _git.Git("checkout-index", "-a", "-f");
        for (var i = 0; i < cases.Count; i++)
        {
            var (name, text) = cases[i];
            var content = Encoding.UTF8.GetBytes(text);
            var actual = WorkingTreeEncoding.Find(name)!.ToWorkingTree(content) ?? content;
            var expected = File.ReadAllBytes(Path.Join(_git.Path, $"f{i}"));
            if (OperatingSystem.IsMacOS() && name is "UTF-16" or "utf16" or "UTF-32" && !actual.Span.SequenceEqual(expected))
            {
                // The byte order that is not in the name depends on the version of the system.
                Assert.Equal(actual.Length, expected.Length);
                continue;
            }

            Assert.True(actual.Span.SequenceEqual(expected), $"{name}: {text[..Math.Min(text.Length, 20)]} gives {Convert.ToHexString(actual.Span[..Math.Min(actual.Length, 40)])}");
        }
    }

    [Theory]
    [InlineData("SHIFT-JIS")]
    [InlineData("EUC-JP")]
    [InlineData("BIG5")]
    [InlineData("GB18030")]
    [InlineData("CP1255")]
    [InlineData("CP65001")]
    [InlineData("IBM932")]
    [InlineData("IBM936")]
    [InlineData("IBM1252")]
    [InlineData("IBM737")]
    [InlineData("WINDOWS-437")]
    [InlineData("WINDOWS-932")]
    [InlineData("WINDOWS-949")]
    [InlineData("CP")]
    [InlineData("ISO-8859-7")]
    [InlineData("ISO-8859-+1")]
    [InlineData("UTF-7")]
    [InlineData("UTF-32LE-BOM")]
    [InlineData("\u0131bm437")]
    [InlineData("x\0")]
    public void Other_encodings_are_not_available(string name) => Assert.Null(WorkingTreeEncoding.Find(name));

    [Fact]
    public void Second_code_of_a_character_is_refused()
    {
        var encoding = WorkingTreeEncoding.Find("CP932")!;

        Assert.Equal("\u2252"u8, encoding.ToRepository(new byte[] { 0x81, 0xE0 }).Span);
        Assert.Throws<GitInvalidDataException>(() => encoding.ToRepository(new byte[] { 0x87, 0x90 }));
    }

    [Theory]
    [InlineData("UTF-8", true)]
    [InlineData("utf8", true)]
    [InlineData("UTF-88", false)]
    [InlineData("UTF--8", false)]
    [InlineData("8", false)]
    public void Names_of_the_default_encoding_are_known(string name, bool isUtf8) => Assert.Equal(isUtf8, WorkingTreeEncoding.IsUtf8(name));

    [Fact]
    public void Random_contents_are_converted_or_refused()
    {
        var random = new Random(9);
        foreach (var name in UnicodeNames.Concat(CodePageNames))
        {
            var encoding = WorkingTreeEncoding.Find(name)!;
            for (var i = 0; i < 50; i++)
            {
                var content = new byte[random.Next(200)];
                random.NextBytes(content);
                try
                {
                    // What was read can be written.
                    Assert.NotNull(encoding.ToWorkingTree(encoding.ToRepository(content)));
                }
                catch (GitInvalidDataException)
                {
                }

                encoding.ToWorkingTree(content);
            }
        }
    }

    private void WriteAttributes(IEnumerable<string> names) =>
        File.WriteAllText(Path.Join(_git.Path, ".gitattributes"), string.Concat(names.Select((n, i) => $"f{i} -text working-tree-encoding={n}\n")));

    private string[] Hash(int count) =>
        _git.GitWithInput(Encoding.ASCII.GetBytes(string.Concat(Enumerable.Range(0, count).Select(i => $"f{i}\n"))), "hash-object", "--stdin-paths").Split('\n');

    /// <summary>Finds the encodings that the installed Git knows. It reports an error for the others.</summary>
    private HashSet<string> FindAvailable(IEnumerable<string> names)
    {
        var all = names.Distinct().ToList();
        WriteAttributes(all);

        var id = _git.GitWithInput("a"u8, "hash-object", "-w", "--stdin");
        var available = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < all.Count; i++)
        {
            using var process = _git.StartProcess("cat-file", "--filters", $"--path=f{i}", id);
            process.StandardInput.Close();
            process.StandardOutput.ReadToEnd();
            if (process.StandardError.ReadToEnd().Length == 0)
            {
                available.Add(all[i]);
            }

            process.WaitForExit();
        }

        Assert.Contains("UTF-16", available);
        return available;
    }
}
