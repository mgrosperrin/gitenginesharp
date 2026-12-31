using System.Globalization;
using GitEngineSharp.Configuration;

namespace GitEngineSharp.Repositories;

/// <summary>
/// Finds who is changing the repository, like Git: in environment variables, then in the configuration, then from the name of the user of
/// the computer.
/// </summary>
/// <param name="configuration">The configuration of the repository.</param>
/// <param name="getVariable">Gives an environment variable, or null if it is not set.</param>
internal sealed class IdentityResolver(GitConfiguration configuration, Func<string, string?> getVariable)
{
    private const string Advice = "Set 'user.name' and 'user.email' in the configuration.";

    private static readonly string[] DateFormats =
        ["yyyy-MM-dd'T'HH:mm:sszzz", "yyyy-MM-dd HH:mm:ss zzz", "yyyy-MM-dd'T'HH:mm:ss'Z'", "ddd, d MMM yyyy HH:mm:ss zzz"];

    /// <summary>Gives the committer, with the current date unless a variable gives another one.</summary>
    /// <param name="isStrict">
    /// Whether to refuse an identity that Git would not write in a commit. For the history of references, Git accepts anything.
    /// </param>
    /// <exception cref="GitException">The identity is not known, or a variable is invalid.</exception>
    public GitIdentity GetCommitter(bool isStrict)
    {
        var name = Clean(getVariable("GIT_COMMITTER_NAME") ?? GetSetting("name") ?? Guess("name", Environment.UserName, isStrict));
        if (name.Length == 0)
        {
            name = isStrict ? throw new GitException($"The name of the committer is empty. {Advice}") : Environment.UserName;
        }

        var email = getVariable("GIT_COMMITTER_EMAIL")
            ?? GetSetting("email")
            ?? (getVariable("EMAIL") is { Length: > 0 } general ? Guess("email", general, isStrict) : Guess("email", GuessEmail(isStrict), isStrict));
        var date = GetDate(getVariable("GIT_COMMITTER_DATE"));
        return new GitIdentity(name, Clean(email), date.ToUnixTimeSeconds(), (int)date.Offset.TotalMinutes);
    }

    private static DateTimeOffset GetDate(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return DateTimeOffset.Now;
        }

        // Git's own format: a number of seconds and an offset.
        if (text.TrimStart('@').Split(' ') is [var seconds, ['+' or '-', _, _, _, _] offset]
            && long.TryParse(seconds, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            && number <= DateTimeOffset.MaxValue.AddDays(-1).ToUnixTimeSeconds()
            && int.TryParse(offset, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value)
            && Math.Abs((value / 100 * 60) + (value % 100)) <= 14 * 60)
        {
            return DateTimeOffset.FromUnixTimeSeconds(number).ToOffset(TimeSpan.FromMinutes((value / 100 * 60) + (value % 100)));
        }

        return DateTimeOffset.TryParseExact(text, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)
            && date.ToUnixTimeSeconds() >= 0
            ? date
            : throw new GitException(
                $"The value '{UntrustedText.Neutralize(text)}' of GIT_COMMITTER_DATE is not supported. Use for instance '2005-04-07T22:13:13+02:00'.");
    }

    private static string GuessEmail(bool isStrict)
    {
        // Git would also ask the network for the full name of the computer.
        var computer = ConfigurationSources.ReadHostName();
        return computer.Contains('.', StringComparison.Ordinal) ? $"{Environment.UserName}@{computer}"
            : isStrict ? throw new GitException($"The email address of the committer is not known. {Advice}")
            : $"{Environment.UserName}@{computer}.(none)";
    }

    /// <summary>Removes what cannot be written in an identity: like Git, everywhere for some characters and at both ends for others.</summary>
    private static string Clean(string text) =>
        new GitIdentity("x", string.Concat(text.Where(c => c is not ('<' or '>' or '\n' or '\0'))), DateTimeOffset.UnixEpoch).Email;

    private string? GetSetting(string key) => configuration.GetString($"committer.{key}") ?? configuration.GetString($"user.{key}");

    private string Guess(string key, string value, bool isStrict) => isStrict && configuration.GetBoolean("user.useConfigOnly") == true
        ? throw new GitException($"'user.{key}' is not set, and 'user.useConfigOnly' forbids guessing it.")
        : value;
}
