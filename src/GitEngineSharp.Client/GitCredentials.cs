using System.Net.Http.Headers;
using System.Text;

namespace GitEngineSharp;

/// <summary>What proves to the server who is calling. Never shown, logged or sent to another server.</summary>
public sealed class GitCredentials
{
    // Some servers accept a token as the user name. Shorter names are not secrets, and hiding them would hide the explanation.
    private const int MinSecretNameLength = 16;

    // The longest first, since one can contain another.
    private readonly string[] _secrets;

    private GitCredentials(string scheme, string parameter, params string[] secrets)
    {
        Header = new AuthenticationHeaderValue(scheme, parameter);
        _secrets = [.. secrets.Append(parameter).SelectMany(GetForms).Distinct().OrderByDescending(s => s.Length)];
    }

    internal AuthenticationHeaderValue Header { get; }

    /// <summary>Uses a name and a password or an access token. This is what most servers expect, GitHub included.</summary>
    /// <param name="userName">The name of the user. Some servers ignore it when the password is a token.</param>
    /// <param name="password">The password or, preferably, an access token.</param>
    /// <returns>The credentials.</returns>
    /// <exception cref="ArgumentException">The name contains a colon, or a value contains a control character.</exception>
    public static GitCredentials Basic(string userName, string password)
    {
        ArgumentNullException.ThrowIfNull(userName);
        ArgumentException.ThrowIfNullOrEmpty(password);

        // The values never appear in the messages.
        if (userName.Contains(':', StringComparison.Ordinal) || userName.Any(char.IsControl))
        {
            throw new ArgumentException("The user name contains a colon or a control character.", nameof(userName));
        }

        return password.Any(char.IsControl)
            ? throw new ArgumentException("The password contains a control character.", nameof(password))
            : new GitCredentials(
                "Basic",
                Convert.ToBase64String(Encoding.UTF8.GetBytes($"{userName}:{password}")),
                userName.Length < MinSecretNameLength ? [password] : [password, userName]);
    }

    /// <summary>Uses a token as is, for example a Microsoft Entra token for Azure DevOps.</summary>
    /// <param name="token">The token.</param>
    /// <returns>The credentials.</returns>
    /// <exception cref="ArgumentException">The token contains a character that such a token cannot have.</exception>
    public static GitCredentials Bearer(string token)
    {
        ArgumentException.ThrowIfNullOrEmpty(token);
        return token.All(c => char.IsAsciiLetterOrDigit(c) || "-._~+/=".Contains(c, StringComparison.Ordinal))
            ? new GitCredentials("Bearer", token)
            : throw new ArgumentException("The token contains a forbidden character.", nameof(token));
    }

    /// <summary>Says which kind of credentials this is, without revealing them.</summary>
    /// <returns>A text without any secret.</returns>
    public override string ToString() => $"{Header.Scheme} credentials (hidden)";

    /// <summary>The secret as it is, in a URL, and in hexadecimal: .NET shows malformed answers this way.</summary>
    private static string[] GetForms(string secret)
    {
        var bytes = Encoding.UTF8.GetBytes(secret);
        return [secret, Uri.EscapeDataString(secret), Convert.ToHexString(bytes), BitConverter.ToString(bytes)];
    }

    /// <summary>The length of the longest text that <see cref="Redact(string)"/> hides.</summary>
    internal int MaxSecretLength => _secrets[0].Length;

    /// <summary>Hides the secrets from a text that a server could have sent back.</summary>
    internal string Redact(string text) =>
        _secrets.Aggregate(text, (current, secret) => current.Replace(secret, "***", StringComparison.Ordinal));

    /// <summary>Whether an error or one of its causes shows a secret, because the server sent it back.</summary>
    internal bool IsShownBy(Exception error) => _secrets.Any(s => error.ToString().Contains(s, StringComparison.Ordinal));

    /// <summary>Creates the same error without the secrets, and so without its causes.</summary>
    internal Exception Redact(Exception error)
    {
        var message = Redact(error.Message);
        return error switch
        {
            GitHttpException { StatusCode: { } status } => new GitHttpException(message, status),
            GitHttpException => new GitHttpException(message),
            GitServerException => new GitServerException(message),
            GitInvalidDataException => new GitInvalidDataException(message),
            HttpRequestException e => new HttpRequestException(e.HttpRequestError, message, null, e.StatusCode),
            IOException => new IOException(message),
            OperationCanceledException e => new OperationCanceledException(message, e.CancellationToken),
            _ => new GitException(message),
        };
    }
}
