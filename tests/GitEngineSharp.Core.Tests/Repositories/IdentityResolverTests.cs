using GitEngineSharp.Configuration;
using GitEngineSharp.Repositories;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.Repositories;

public sealed class IdentityResolverTests : IDisposable
{
    private readonly TestRepository _git = new();

    [Theory]
    [InlineData("", "GIT_COMMITTER_NAME=N", "GIT_COMMITTER_EMAIL=e@x")]
    [InlineData("user.name=U;user.email=u@x;committer.name=C;committer.email=c@x")]
    [InlineData("user.name=U;user.email=u@x;committer.name=C;committer.email=c@x", "GIT_COMMITTER_NAME=N", "EMAIL=other")]
    [InlineData("user.name=U;user.email=u@x")]
    [InlineData("user.name=U", "EMAIL=e@x")]
    [InlineData("user.name=U;user.useConfigOnly=true", "EMAIL=e@x")]
    [InlineData("user.name=U;user.useConfigOnly=true")]
    [InlineData("user.email=u@x;user.useConfigOnly=true")]
    [InlineData("user.name=;user.email=u@x")]
    [InlineData("user.name=U;user.email=u@x", "GIT_COMMITTER_NAME=")]
    [InlineData("user.name=U;user.email=u@x", "GIT_COMMITTER_EMAIL=")]
    [InlineData("user.name=U;user.email=u@x", "GIT_COMMITTER_NAME= .;<")]
    [InlineData("user.name=U;user.email=u@x", "GIT_COMMITTER_NAME= \"a<b>c\nd\". ", "GIT_COMMITTER_EMAIL= <e@x> ")]
    [InlineData("user.name=U;user.email=u@x", "GIT_COMMITTER_DATE=@1600000000 -0130")]
    [InlineData("user.name=U;user.email=u@x", "GIT_COMMITTER_DATE=2005-04-07T22:13:13+02:30")]
    [InlineData("user.name=U;user.email=u@x", "GIT_COMMITTER_DATE=Thu, 7 Apr 2005 22:13:13 +0200")]
    [InlineData("user.name=U;user.email=u@x", "GIT_COMMITTER_DATE=nonsense")]
    public void Committer_is_the_same_as_with_Git(string settings, params string[] variables)
    {
        foreach (var setting in settings.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(s => s.Split('=')))
        {
            _git.Git("config", setting[0], setting[1]);
        }

        var environment = variables.Append(variables.Any(v => v.StartsWith("GIT_COMMITTER_DATE", StringComparison.Ordinal)) ? "X=" : $"GIT_COMMITTER_DATE={TestRepository.Date}")
            .Select(v => v.Split('=', 2)).ToDictionary(v => v[0], v => v[1]);
        var (exitCode, expected) = RunGit(environment);
        var resolver = CreateResolver(environment);
        if (exitCode != 0)
        {
            Assert.Throws<GitException>(() => resolver.GetCommitter(isStrict: true));
        }
        else
        {
            var identity = resolver.GetCommitter(isStrict: true);
            var offset = Math.Abs(identity.OffsetMinutes);
            Assert.Equal(expected, $"{identity.Name} <{identity.Email}> {identity.UnixTimeSeconds} {(identity.OffsetMinutes < 0 ? '-' : '+')}{offset / 60:00}{offset % 60:00}\n");
        }
    }

    [Theory]
    [InlineData("user.name=U;user.email=u@x;author.name=A;author.email=a@x;committer.name=C")]
    [InlineData("user.name=U;user.email=u@x;committer.name=C;committer.email=c@x", "GIT_COMMITTER_NAME=N")]
    [InlineData("author.name=A;user.useConfigOnly=true")]
    [InlineData("user.name=U", "GIT_AUTHOR_EMAIL=e@x", "GIT_AUTHOR_DATE=@1600000000 -0130")]
    [InlineData("user.name=U;user.email=u@x", "GIT_AUTHOR_NAME=")]
    [InlineData("user.name=U;user.email=u@x", "GIT_AUTHOR_DATE=nonsense")]
    public void Author_is_the_same_as_with_Git(string settings, params string[] variables)
    {
        foreach (var setting in settings.Split(';').Select(s => s.Split('=')))
        {
            _git.Git("config", setting[0], setting[1]);
        }

        var environment = new Dictionary<string, string> { ["GIT_AUTHOR_DATE"] = TestRepository.Date };
        foreach (var variable in variables.Select(v => v.Split('=', 2)))
        {
            environment[variable[0]] = variable[1];
        }

        var (exitCode, expected) = RunGit(environment, "GIT_AUTHOR_IDENT");
        var resolver = CreateResolver(environment);
        if (exitCode != 0)
        {
            Assert.Throws<GitException>(resolver.GetAuthor);
        }
        else
        {
            var identity = resolver.GetAuthor();
            Assert.StartsWith($"{identity.Name} <{identity.Email}> {identity.UnixTimeSeconds} ", expected, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void History_of_references_accepts_a_guessed_identity()
    {
        _git.Git("config", "user.useConfigOnly", "true");
        var resolver = CreateResolver([]);
        Assert.Throws<GitException>(() => resolver.GetCommitter(isStrict: true));
        var identity = resolver.GetCommitter(isStrict: false);
        Assert.NotEmpty(identity.Name);
        Assert.Contains("@", identity.Email, StringComparison.Ordinal);
        Assert.True((DateTimeOffset.Now - identity.When).Duration() < TimeSpan.FromMinutes(1));
    }

    public void Dispose() => _git.Dispose();

    private (int ExitCode, string Output) RunGit(Dictionary<string, string> variables, string name = "GIT_COMMITTER_IDENT")
    {
        // The default identity of the tests is not wanted here.
        var start = new System.Diagnostics.ProcessStartInfo("git", ["var", name])
        {
            WorkingDirectory = _git.Path,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
        };
        foreach (var variable in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase) || k == "EMAIL").ToList())
        {
            start.Environment.Remove(variable);
        }

        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = Path.Join(_git.Root, "empty.config");
        foreach (var (variable, value) in variables)
        {
            start.Environment[variable] = value;
        }

        using var process = System.Diagnostics.Process.Start(start)!;
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }

    private IdentityResolver CreateResolver(Dictionary<string, string> variables) =>
        new(new GitConfiguration(new ConfigurationSources { GitDirectory = Path.Join(_git.Path, ".git"), CommonDirectory = Path.Join(_git.Path, ".git") }), variables.GetValueOrDefault);
}
