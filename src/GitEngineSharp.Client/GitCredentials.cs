using System.Net.Http.Headers;
using System.Text;

namespace GitEngineSharp;

/// <summary>What proves to the server who is calling. Never shown, logged or sent to another server.</summary>
public sealed class GitCredentials
{
    private readonly string _secret;

    private GitCredentials(string scheme, string parameter, string secret)
    {
        Header = new AuthenticationHeaderValue(scheme, parameter);
        _secret = secret;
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
            : new GitCredentials("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{userName}:{password}")), password);
    }

    /// <summary>Uses a token as is, for example a Microsoft Entra token for Azure DevOps.</summary>
    /// <param name="token">The token.</param>
    /// <returns>The credentials.</returns>
    /// <exception cref="ArgumentException">The token contains a character that such a token cannot have.</exception>
    public static GitCredentials Bearer(string token)
    {
        ArgumentException.ThrowIfNullOrEmpty(token);
        return token.All(c => char.IsAsciiLetterOrDigit(c) || "-._~+/=".Contains(c, StringComparison.Ordinal))
            ? new GitCredentials("Bearer", token, token)
            : throw new ArgumentException("The token contains a forbidden character.", nameof(token));
    }

    /// <summary>Says which kind of credentials this is, without revealing them.</summary>
    /// <returns>A text without any secret.</returns>
    public override string ToString() => $"{Header.Scheme} credentials (hidden)";

    /// <summary>Hides the secret from a text that a server could have sent back.</summary>
    internal string Redact(string text) => text
        .Replace(_secret, "***", StringComparison.Ordinal)
        .Replace(Header.Parameter!, "***", StringComparison.Ordinal);
}
