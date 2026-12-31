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
    /// push. The client that the library creates has no such limit: use a cancellation token.
    /// Its default headers are sent to every server reached, including after a redirect, so they must not contain secrets.
    /// A default "Authorization" header is detected: a redirect to another server is then refused.
    /// </remarks>
    public HttpClient? HttpClient { get; init; }

    /// <summary>
    /// Whether "http://" is accepted. False by default: contents and credentials would travel in clear text,
    /// and anyone on the network could read or replace them.
    /// </summary>
    public bool AllowUnencryptedHttp { get; init; }
}
