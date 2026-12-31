using System.Text;
using System.Text.RegularExpressions;
using GitEngineSharp.Attributes;
using GitEngineSharp.Configuration;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.Attributes;

public sealed class AttributeReaderTests : IDisposable
{
    private static readonly Regex TextBeforeStars = new(@"^([^*?\[\\\n]*[^*?\[\\\n/])\*{2,}", RegexOptions.Multiline);

    private readonly TestRepository _git = new();
    private readonly List<string> _warnings = [];
    private readonly HashSet<string> _files = [];

    public void Dispose() => _git.Dispose();

    [Theory]
    [InlineData("a -x=1 =3\nb -x=1\nc x=\nd !\ne x= y\nf -\nf -=1\nf --z")]
    [InlineData("[attr]m a=1 b\n[attr]m c\n* m\nb m=2\nc -m\nd !m\ne a m -c\nf m a=3")]
    [InlineData("* binary\nb -binary\nc binary diff\nd diff binary\ne binary=1")]
    [InlineData("\"a b\"x\n\"a\\000b\" y\n\"a\\q\" z\n\"a z\n\"[attr]foo bar\" w\nb foo\n[attr] q\n\"\\141\" oct\n\"\\400\" n\n\"b\\\" n")]
    [InlineData("[attr]x x y\n* x\n[attr]p q\n[attr]q p r\nb p")]
    [InlineData("a/ x\n/ y\n* s=1\n!b z\n\\!c w\n  # c\n\t\ta  t\tu \r\n# b v\n[attr]- e\n[attr]é e\n* é")]
    [InlineData("\uFEFFa x\nb y\nc z\0 t\nd u")]
    [InlineData("d/e x\n/d/e y\nd/** z\n**/e w\nd/*e u\n/e t\ne s\nd* r\n**e q\n*/e p\nd/e/ o\nd\\/e n")]
    public void Lines_are_understood_like_Git(string content)
    {
        Write(".gitattributes", content);
        string[] paths = ["a", "b", "c", "d", "e", "f", "a b", "!c", "a\\q", "[attr]", "d/e", "d/f/e", "da/e", "da/f/e"];
        Compare(paths.Where(p => !OperatingSystem.IsWindows() || !p.Contains('\\', StringComparison.Ordinal)));
    }

    [Fact]
    public void Precedence_is_that_of_Git()
    {
        Write(".git/info/attributes", "*.i a=info\n[attr]m from=info\n");
        Write("user", "* a=user b=user c=user d=user\n[attr]m from=user\n[attr]n from=user\nx/y n");
        Write(".gitattributes", "* a=root b=root c=root m\n[attr]n from=root\nx/z n");
        Write("x/.gitattributes", "* a=x b=x\n[attr]m from=x\ny/w a=xyw");
        Write("x/y/.gitattributes", "* a=y !d\nw/v a=yv\nx/y/w n");
        _git.Git("config", "core.attributesFile", "user");

        Compare(["f", "f.i", "x/f", "x/f.i", "x/y", "x/z", "x/y/f", "x/y/w", "x/y/w/v", "x/y/w/v.i", "w/v", "y/w", "x/yy/f"]);

        // A macro cannot be defined in a subdirectory.
        Assert.Contains(_warnings, w => w.Contains("Line 2 of 'x/.gitattributes'", StringComparison.Ordinal));
    }

    [Fact]
    public void Random_files_give_the_same_attributes_as_Git()
    {
        var random = new Random(42);
        string[] directories = ["", "a/", "a/b/", "B/"];
        for (var round = 0; round < 12; round++)
        {
            _git.Git("config", "core.ignoreCase", round % 3 == 0 ? "true" : "false");
            foreach (var directory in directories)
            {
                Write($"{directory}.gitattributes", CreateFile(random));
            }

            Write(".git/info/attributes", round % 2 == 0 ? CreateFile(random) : "");
            Assert.NotEqual(0, Compare(Enumerable.Range(0, 400).Select(_ => CreatePath(random)).Distinct()));
        }
    }

    [Fact]
    public void Random_bytes_give_the_same_attributes_as_Git()
    {
        var random = new Random(7);
        var alphabet = "ab*?[]!-=\\/\"# \t\r\n\n\0[attr]"u8.ToArray();
        for (var round = 0; round < 12; round++)
        {
            var content = Encoding.ASCII.GetString([.. Enumerable.Range(0, 600).Select(_ => alphabet[random.Next(alphabet.Length)])]);
            Write(".gitattributes", RemoveDoubtfulStars(content));
            Compare(["a", "b", "ab", "a/b", "b/a", "a/b/a", "[]", "-", "!a", "a=b", "#a", "attr"]);
        }
    }

    [Fact]
    public void Limits_are_those_of_Git()
    {
        Write(".gitattributes", $"a x={new string('v', 2043)}\nb x={new string('v', 2044)}\nc y");
        Compare(["a", "b", "c"]);
        Assert.Equal(["Line 2 of '.gitattributes' is ignored: it is too long."], _warnings.Distinct());

        var warnings = new List<string>();
        var large = new byte[AttributeFile.MaxLength];
        Assert.Empty(AttributeFile.Parse(new AttributeContent(large, false), "large", true, false, warnings.Add).Rules);
        Assert.Contains("too large", Assert.Single(warnings), StringComparison.Ordinal);
    }

    [Fact]
    public void Hostile_file_needs_neither_recursion_nor_many_warnings()
    {
        const int Count = 200_000;
        var content = new StringBuilder();
        for (var i = 0; i < Count; i++)
        {
            content.Append(System.Globalization.CultureInfo.InvariantCulture, $"[attr]m{i} m{i + 1}\n= =\n");
        }

        content.Append("* m0");
        var warnings = new List<string>();
        var bytes = Encoding.ASCII.GetBytes(content.ToString());
        var reader = new AttributeReader(path => path == ".gitattributes" ? new AttributeContent(bytes, true) : null, warn: warnings.Add);

        Assert.True(reader.Get("f")[$"m{Count}"].IsSet);
        Assert.Equal(101, warnings.Count);
    }

    [Fact]
    public void Files_of_the_user_and_of_the_computer_are_found()
    {
        var home = Path.Join(_git.Root, "home");
        var bin = Path.Join(_git.Root, "prefix", "bin");
        Directory.CreateDirectory(Path.Join(home, ".config", "git"));
        Directory.CreateDirectory(Path.Join(home, "xdg", "git"));
        Directory.CreateDirectory(bin);
        Directory.CreateDirectory(Path.Join(_git.Root, "prefix", "etc"));
        File.WriteAllText(Path.Join(bin, OperatingSystem.IsWindows() ? "git.exe" : "git"), "");
        File.WriteAllText(Path.Join(_git.Root, "prefix", "etc", "gitconfig"), "");
        File.WriteAllText(Path.Join(_git.Root, "prefix", "etc", "gitattributes"), "* a=system b=system");
        File.WriteAllText(Path.Join(home, ".config", "git", "attributes"), "* a=user");
        File.WriteAllText(Path.Join(home, "xdg", "git", "attributes"), "* a=xdg");
        var variables = new Dictionary<string, string?> { ["HOME"] = home, ["PATH"] = bin };

        Assert.Equal("user system", Show());
        variables["XDG_CONFIG_HOME"] = Path.Join(home, "xdg");
        Assert.Equal("xdg system", Show());
        variables["GIT_ATTR_NOSYSTEM"] = "1";
        Assert.Equal("xdg unspecified", Show());
        _git.Git("config", "core.attributesFile", "missing");
        Assert.Equal("unspecified unspecified", Show());

        string Show()
        {
            var attributes = CreateReader(ConfigurationSources.FromEnvironment(variables.GetValueOrDefault), isCached: false).Get("f");
            return $"{attributes["a"]} {attributes["b"]}";
        }
    }

    [Fact]
    public void Symbolic_link_is_not_followed_in_the_working_tree()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Write("target", "* x");
        File.CreateSymbolicLink(Path.Join(_git.Path, ".gitattributes"), "target");

        Assert.False(CreateReader(new ConfigurationSources(), isCached: false).Get("f")["x"].IsSet);
        Assert.Contains("symbolic link", Assert.Single(_warnings), StringComparison.Ordinal);
        Assert.Empty(_git.Git("check-attr", "-a", "f"));
    }

    [Fact]
    public void Only_ordinary_files_are_read()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var pipe = Path.Join(_git.Root, "pipe");
        using (var process = System.Diagnostics.Process.Start("mkfifo", pipe))
        {
            process.WaitForExit();
        }

        var zero = Path.Join(_git.Root, "zero");
        File.CreateSymbolicLink(zero, "/dev/zero");
        var linkToPipe = Path.Join(_git.Root, "link-to-pipe");
        File.CreateSymbolicLink(linkToPipe, pipe);
        foreach (var path in new[] { pipe, linkToPipe, zero, _git.Path })
        {
            _warnings.Clear();
            Assert.Null(AttributeSources.ReadFile(path, followsLinks: true, _warnings.Add));
            Assert.Contains("not an ordinary file", Assert.Single(_warnings), StringComparison.Ordinal);
        }

        _warnings.Clear();
        Assert.Null(AttributeSources.ReadFile(pipe, followsLinks: false, _warnings.Add));
        Assert.Single(_warnings);

        // The usual ways to have no file are not reported.
        _warnings.Clear();
        Assert.Null(AttributeSources.ReadFile("/dev/null", followsLinks: true, _warnings.Add));
        Assert.Null(AttributeSources.ReadFile(Path.Join(_git.Root, "missing"), followsLinks: true, _warnings.Add));
        Assert.Empty(_warnings);

        Write("target", "* x");
        var link = Path.Join(_git.Root, "link");
        File.CreateSymbolicLink(link, Path.Join(_git.Path, "target"));
        Assert.Equal("* x"u8, AttributeSources.ReadFile(link, followsLinks: true, _warnings.Add)!.Value.Bytes.Span);
    }

    [Fact]
    public void Too_large_file_is_ignored()
    {
        var path = Path.Join(_git.Root, "large");
        using (var file = File.Create(path))
        {
            file.SetLength(AttributeFile.MaxLength);
        }

        Assert.Null(AttributeSources.ReadFile(path, followsLinks: true, _warnings.Add));
        Assert.Contains("too large", Assert.Single(_warnings), StringComparison.Ordinal);
    }

    private static string CreateFile(Random random)
    {
        string[] pieces = ["a", "b", "A", "B", "ab", "*", "**", "?", "/", "/", "/", "[ab]", "[!a]", "[a-b]", "\\a", ".x", "**/", "/**", "!", "\"", " "];
        string[] states = ["x", "-x", "!x", "x=1", "y", "-y", "y=2", "m", "-m", "!m", "m=3", "n", "binary", "-text", "z=\u00e9"];
        var content = new StringBuilder("[attr]m x=m y\n[attr]n m -z\n");
        for (var i = random.Next(12); i >= 0; i--)
        {
            for (var j = random.Next(1, 6); j > 0; j--)
            {
                content.Append(pieces[random.Next(pieces.Length)]);
            }

            for (var j = random.Next(1, 4); j > 0; j--)
            {
                content.Append(' ').Append(states[random.Next(states.Length)]);
            }

            content.Append('\n');
        }

        return RemoveDoubtfulStars(content.ToString());
    }

    /// <summary>Before version 2.52, Git gives "**" a special meaning after a text without wildcards, as in "a**/b".</summary>
    private static string RemoveDoubtfulStars(string content) => TextBeforeStars.Replace(content, "$1*");

    private static string CreatePath(Random random)
    {
        string[] names = ["a", "b", "A", "B", "ab", "aB", "a.x", "b.x", "ba", "abb", "x", "!a"];
        return string.Join('/', Enumerable.Range(0, random.Next(1, 5)).Select(_ => names[random.Next(names.Length)]));
    }

    private void Write(string path, string content) => WriteBytes(path, Encoding.UTF8.GetBytes(content));

    private void WriteBytes(string path, byte[] content)
    {
        var file = Path.Join(_git.Path, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, content);
        _files.Add(path);
    }

    /// <summary>Compares all the attributes of paths, with the files of the working tree and with those of the index.</summary>
    /// <returns>The number of attributes.</returns>
    private int Compare(IEnumerable<string> paths)
    {
        var count = 0;
        var all = paths.ToList();
        _git.Git("add", "-A");
        var input = Encoding.UTF8.GetBytes(string.Concat(all.Select(p => p + "\0")));
        foreach (var isCached in new[] { false, true })
        {
            var fields = _git.GitWithInput(input, ["check-attr", .. isCached ? ["--cached"] : Array.Empty<string>(), "-z", "--stdin", "-a"]).Split('\0');
            var expected = fields.Chunk(3).Where(f => f.Length == 3).Select(f => $"{f[0]}: {f[1]}: {f[2]}").Order(StringComparer.Ordinal).ToList();
            count += expected.Count;
            var reader = CreateReader(new ConfigurationSources(), isCached);
            var actual = all.SelectMany(
                p => reader.Get(p).Values.Where(v => v.Value.State != AttributeState.Unspecified).Select(v => $"{p}: {v.Key}: {v.Value}"));
            Assert.Equal(expected, actual.Order(StringComparer.Ordinal));
        }

        return count;
    }

    private AttributeReader CreateReader(ConfigurationSources environment, bool isCached)
    {
        var directory = Path.Join(_git.Path, ".git");
        var configuration = new GitConfiguration(environment with { CommonDirectory = directory, GitDirectory = directory, WorkTree = _git.Path });
        return new AttributeReader(
            path => isCached
                ? _files.Contains(path.ToString())
                    ? new AttributeContent(_git.Run([], "cat-file", "blob", $":{path}"), IsObject: true)
                    : null
                : AttributeSources.ReadFile(Path.Join(_git.Path, path.ToString()), followsLinks: false, _warnings.Add),
            AttributeSources.Load(environment, configuration, directory, _git.Path, _warnings.Add),
            configuration.GetBoolean("core.ignoreCase") ?? false,
            _warnings.Add);
    }
}
