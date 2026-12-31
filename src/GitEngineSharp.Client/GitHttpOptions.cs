namespace GitEngineSharp;

/// <summary>How to reach a server over HTTP.</summary>
public sealed record GitHttpOptions
{
    /// <summary>
    /// The client to use, for example to set a proxy or a certificate. It is not disposed by the library, which creates
    /// its own if there is none.
    /// </summary>
    /// <remarks>
    /// Its <see cref="HttpClient.Timeout"/> covers the whole upload: 100 seconds by default, which is short for a large
    /// push. If its handler follows redirects by itself, which is the default, credentials are not sent after a redirect.
    /// </remarks>
    public HttpClient? HttpClient { get; init; }

    /// <summary>
    /// Whether "http://" is accepted. False by default: contents and credentials would travel in clear text,
    /// and anyone on the network could read or replace them.
    /// </summary>
    public bool AllowUnencryptedHttp { get; init; }
}
