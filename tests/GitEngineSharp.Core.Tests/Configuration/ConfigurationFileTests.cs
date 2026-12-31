using System.Diagnostics;
using System.Text;
using GitEngineSharp.Configuration;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.Configuration;

public sealed class ConfigurationFileTests : IDisposable
{
    private readonly TestRepository _git = new();

    private string FilePath => Path.Join(_git.Root, "file");

    [Fact]
    public void Random_files_are_read_like_Git()
    {
        string[] parts =
        [
            "[a]", "[B.c]", "[a \"X\\\"y\\\\\"]", "[a", "[]", "\n", "\n", "\n", "\r\n", " ", "k", "k2-", "=", " = ", "v", "v w", "\"", "\"a b\"",
            "\\n", "\\t", "\\\"", "\\\\", "\\\n", "\\x", "#", ";", " ; c\n", "é", "\0", "_", "1", "Key = value\n", "other\n",
        ];

        // Before version 2.45, Git replaced each of these characters by a space.
        Write("[a]\nb = x\ty\n"u8.ToArray());
        if (_git.Git("config", "--file", FilePath, "a.b") == "x\ty")
        {
            parts = [.. parts, "\t", "\r"];
        }

        var random = new Random(31);
        var validCount = 0;
        for (var i = 0; i < 500; i++)
        {
            var text = (i % 10 == 0 ? "" : "[s]\n") + string.Concat(Enumerable.Range(0, random.Next(1, 12)).Select(_ => parts[random.Next(parts.Length)]));
            var content = Encoding.UTF8.GetBytes(text);
            Write(content);
            var (exitCode, expected) = _git.TryRun("config", "--file", FilePath, "--list", "-z");
            string? actual = null;
            try
            {
                actual = Format(ConfigurationFile.Parse(content, "file"));
            }
            catch (GitInvalidDataException)
            {
            }

            Assert.True(actual == (exitCode == 0 ? expected : null), $"{text}\n--- Git:\n{(exitCode == 0 ? expected : "error")}\n--- Actual:\n{actual ?? "error"}");
            validCount += exitCode == 0 ? 1 : 0;
        }

        Assert.InRange(validCount, 50, 450);
    }

    [Fact]
    public void Random_changes_give_the_same_file_as_Git()
    {
        string[] lines =
        [
            "[a]\n", "[a]\n", "[b]\n", "[A \"s\"]\n", "[b] x = 1\n", "\tx = 1\n", "\tx = 2\n", "  y = 2 ; comment\n", "Z\n", "\n", "# comment\n", "\t; other\n",
            "x = a\\\n b\n", "[c]\r\nx = 1\r\n",
        ];
        string[] keys = ["a.x", "a.y", "a.New", "b.x", "a.s.x", "A.s.New", "c.x", "new.Sub \"\\.Key", "c.z"];
        string[] values = ["v", "", " a", "a ", "a;b", "a#", "\"q\\", "a\tb\nc", "é", "a  b"];
        var random = new Random(32);
        for (var i = 0; i < 600; i++)
        {
            var text = "[a]\n" + string.Concat(Enumerable.Range(0, random.Next(0, 9)).Select(_ => lines[random.Next(lines.Length)]));
            text = random.Next(4) == 0 ? text[..^1] : text;
            var before = Encoding.UTF8.GetBytes(text);
            Write(before);
            var key = keys[random.Next(keys.Length)];
            var value = values[random.Next(values.Length)];
            var kind = random.Next(3);
            var (exitCode, _) = kind switch
            {
                0 => _git.TryRun("config", "--file", FilePath, key, value),
                1 => _git.TryRun("config", "--file", FilePath, "--add", key, value),
                _ => _git.TryRun("config", "--file", FilePath, "--unset-all", key),
            };
            var expected = File.Exists(FilePath) ? File.ReadAllText(FilePath) : "";

            Write(before);
            var configuration = new GitConfiguration(new ConfigurationSources { GlobalFiles = [FilePath] });
            var isDone = true;
            try
            {
                switch (kind)
                {
                    case 0:
                        configuration.Set(key, value, GitConfigurationLevel.Global);
                        break;
                    case 1:
                        configuration.Add(key, value, GitConfigurationLevel.Global);
                        break;
                    default:
                        isDone = configuration.Remove(key, GitConfigurationLevel.Global);
                        break;
                }
            }
            catch (InvalidOperationException)
            {
                isDone = false;
            }

            var actual = File.ReadAllText(FilePath);
            Assert.True(
                isDone == (exitCode == 0) && expected == actual,
                $"{kind} {key} {value} {exitCode}\n{text}\n--- Git:\n{expected}\n--- Actual:\n{actual}");
            if (isDone && kind < 2)
            {
                Assert.Equal(value, configuration.GetAll(key)[^1].Value);
            }
        }
    }

    [Theory]
    [InlineData("[a]\nk = v \\\n\nx = 1\n")]
    [InlineData("[a]\nk = v \\\n  \\\n")]
    [InlineData("x = 1\n[a]\nx = 2\n")]
    public void Particular_files_are_read_like_Git(string text)
    {
        var content = Encoding.UTF8.GetBytes(text);
        Write(content);
        Assert.Equal(_git.TryRun("config", "--file", FilePath, "--list", "-z").Output, Format(ConfigurationFile.Parse(content, "file")));
    }

    [Fact]
    public void Hostile_file_takes_a_bounded_time_and_memory()
    {
        var name = new string('s', 20_000);
        Write(Encoding.UTF8.GetBytes($"[a \"{name}\"]\n{string.Concat(Enumerable.Repeat("b\n", 20_000))}"));
        Assert.Throws<GitInvalidDataException>(() => new GitConfiguration(new ConfigurationSources { GlobalFiles = [FilePath] }));

        Write(Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("[a]\nk=1\n", 100_000)) + "o=2\n"));
        var configuration = new GitConfiguration(new ConfigurationSources { GlobalFiles = [FilePath] });
        var time = Stopwatch.StartNew();
        Assert.True(configuration.Remove("a.k", GitConfigurationLevel.Global));
        Assert.InRange(time.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(10));
        Assert.Single(configuration.Entries);
    }

    public void Dispose() => _git.Dispose();

    private static string Format(ConfigurationFile file) =>
        string.Concat(file.Entries.Select(e => $"{e.Key}{(e.Value is null ? "" : "\n" + Encoding.UTF8.GetString(e.Value))}\0"));

    private void Write(byte[] content) => File.WriteAllBytes(FilePath, content);
}
