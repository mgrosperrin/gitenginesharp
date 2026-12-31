using GitEngineSharp.Configuration;
using GitEngineSharp.Features;
using GitEngineSharp.Http;
using GitEngineSharp.Protocol;

namespace GitEngineSharp.Remotes;

/// <summary>Where to fetch from or to push to, with the credentials for this server only.</summary>
internal sealed class RemoteEndpoint : IDisposable
{
    private readonly IGitTransport? _transport;

    private RemoteEndpoint(string url, OperationSupport support, IGitTransport? transport, GitCredentials? credentials)
    {
        Url = url;
        Support = support;
        _transport = transport;
        Credentials = credentials;
    }

    /// <summary>The URL, without credentials.</summary>
    public string Url { get; }

    /// <summary>Whether the transport is supported.</summary>
    public OperationSupport Support { get; }

    public GitCredentials? Credentials { get; }

    /// <summary>The URL if it uses HTTP, or null.</summary>
    public Uri? Address { get; private init; }

    /// <summary>The name of the user in the original URL, or null.</summary>
    public string? UserName { get; private init; }

    /// <summary>Whether the original URL contains a password.</summary>
    public bool HasPassword { get; private init; }

    /// <summary>Whether the application supplied its own <see cref="HttpClient"/>, and is thus responsible for its settings.</summary>
    public bool UsesApplicationClient { get; private init; }

    /// <summary>The connection to the server. <see cref="Support"/> must be checked first.</summary>
    public IGitTransport Transport => _transport ?? throw new InvalidOperationException("The transport is not supported.");

    /// <summary>Uses a URL that the application gives.</summary>
    /// <exception cref="ArgumentException">The URL is invalid, contains credentials or is not encrypted.</exception>
    public static RemoteEndpoint FromUrl(string url, GitCredentials? credentials, GitRepositoryOptions options, GitHttpOptions httpOptions)
    {
        ArgumentException.ThrowIfNullOrEmpty(url);
        var support = new OperationSupport(options);
        RemoteUrl.CheckTransport(url, support);
        if (!support.IsSupported)
        {
            return new RemoteEndpoint(RemoteUrl.RemoveCredentials(url), support, null, credentials);
        }

        // The URL is not repeated in the message, since it can contain a secret.
        return Uri.TryCreate(url, UriKind.Absolute, out var address)
            ? new RemoteEndpoint(url, support, new HttpTransport(address, credentials, httpOptions), credentials)
            {
                Address = address,
                UsesApplicationClient = httpOptions.HttpClient is not null,
            }
            : throw new ArgumentException("The URL is malformed.", nameof(url));
    }

    public static RemoteEndpoint FromTransport(IGitTransport transport, GitCredentials? credentials) =>
        new("", new OperationSupport(new GitRepositoryOptions()), transport, credentials) { UsesApplicationClient = true };

    /// <summary>Uses the URL of a remote in the configuration of a repository. Unlike the previous methods, accepts credentials in it.</summary>
    /// <param name="url">The URL.</param>
    /// <param name="remoteName">The name of the remote, for the messages.</param>
    /// <param name="getCredentials">
    /// Gives the credentials of the application for the address of the server, or null. They prevail over those of the URL.
    /// </param>
    /// <param name="options">What to do with features that are not supported.</param>
    /// <param name="httpOptions">How to reach the server.</param>
    /// <exception cref="GitException">The URL is invalid.</exception>
    public static RemoteEndpoint FromConfiguration(
        string url, string remoteName, Func<Uri, GitCredentials?> getCredentials, GitRepositoryOptions options, GitHttpOptions httpOptions)
    {
        // The messages never contain the URL, which can contain a secret.
        if (url.Length == 0 || url.Any(char.IsControl))
        {
            throw CreateInvalid(remoteName, "is empty or contains a control character");
        }

        var support = new OperationSupport(options);
        RemoteUrl.CheckTransport(url, support);
        if (!support.IsSupported)
        {
            return new RemoteEndpoint(RemoteUrl.RemoveCredentials(url), support, null, null);
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var original) || original.Host.Length == 0)
        {
            throw CreateInvalid(remoteName, "is malformed");
        }

        if (original.Query.Length > 0 || original.Fragment.Length > 0)
        {
            throw CreateInvalid(remoteName, "has a query or a fragment");
        }

        var address = new UriBuilder(original) { UserName = "", Password = "" }.Uri;
        var separator = original.UserInfo.IndexOf(':', StringComparison.Ordinal);
        var userName = Uri.UnescapeDataString(separator < 0 ? original.UserInfo : original.UserInfo[..separator]);
        var clean = original.UserInfo.Length == 0 ? url : address.AbsoluteUri;
        if (address.Scheme == Uri.UriSchemeHttp && !httpOptions.AllowUnencryptedHttp)
        {
            support.Require(
                GitFeature.UnencryptedTransport,
                $"the URL '{clean}'",
                $"Use the HTTPS URL of the repository, or set {nameof(GitHttpOptions)}.{nameof(GitHttpOptions.AllowUnencryptedHttp)}.");
            return new RemoteEndpoint(clean, support, null, null);
        }

        var credentials = getCredentials(address);
        if (credentials is null && separator >= 0 && separator < original.UserInfo.Length - 1)
        {
            try
            {
                credentials = GitCredentials.Basic(userName, Uri.UnescapeDataString(original.UserInfo[(separator + 1)..]));
            }
            catch (ArgumentException)
            {
                throw CreateInvalid(remoteName, "contains invalid credentials");
            }
        }

        return new RemoteEndpoint(clean, support, new HttpTransport(address, credentials, httpOptions), credentials)
        {
            Address = address,
            UserName = userName.Length == 0 ? null : userName,
            HasPassword = separator >= 0 && separator < original.UserInfo.Length - 1,
            UsesApplicationClient = httpOptions.HttpClient is not null,
        };
    }

    /// <summary>Whether two URLs lead to the same server: credentials for one can be sent to the other.</summary>
    public static bool HasSameOrigin(Uri first, Uri second) =>
        first.Scheme == second.Scheme && first.Port == second.Port && first.IdnHost.Equals(second.IdnHost, StringComparison.OrdinalIgnoreCase);

    public void Dispose() => (_transport as IDisposable)?.Dispose();

    private static GitException CreateInvalid(string remoteName, string problem) =>
        new($"The URL of the remote '{UntrustedText.Neutralize(remoteName)}' {problem}.");
}
