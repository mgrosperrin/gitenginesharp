using System.IO.Pipelines;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using GitEngineSharp.Protocol;

namespace GitEngineSharp.Http;

/// <summary>Git's "smart HTTP" protocol: one request to read the references, then one for each exchange.</summary>
internal sealed class HttpTransport : IGitTransport, IDisposable
{
    private const int MaxRedirects = 10;
    private const int MaxErrorLength = 2048;
    private const string InfoRefs = "/info/refs";

    // Some servers only recognize a Git client by the start of this header.
    private static readonly ProductInfoHeaderValue UserAgent = new("git", "GitEngineSharp");

    private readonly Uri _repository;
    private readonly GitCredentials? _credentials;
    private readonly bool _allowUnencryptedHttp;
    private readonly HttpClient _client;
    private readonly bool _ownsClient;

    /// <exception cref="ArgumentException">The URL is not an absolute HTTPS URL, or contains credentials.</exception>
    public HttpTransport(Uri repository, GitCredentials? credentials, GitHttpOptions options)
    {
        _allowUnencryptedHttp = options.AllowUnencryptedHttp;
        if (!repository.IsAbsoluteUri || !IsAllowedScheme(repository))
        {
            throw new ArgumentException(
                $"The URL must be absolute and start with https://. To accept http://, set {nameof(GitHttpOptions)}.{nameof(GitHttpOptions.AllowUnencryptedHttp)}.",
                nameof(repository));
        }

        if (repository.UserInfo.Length > 0)
        {
            // The URL is not repeated in the message, since it contains a secret.
            throw new ArgumentException($"The URL contains credentials. Use {nameof(GitCredentials)} instead.", nameof(repository));
        }

        if (repository.Query.Length > 0 || repository.Fragment.Length > 0)
        {
            throw new ArgumentException("The URL of a repository cannot have a query or a fragment.", nameof(repository));
        }

        _repository = repository;
        _credentials = credentials;
        _ownsClient = options.HttpClient is null;
        _client = options.HttpClient ?? new HttpClient(CreateHandler()) { Timeout = Timeout.InfiniteTimeSpan };
    }

    /// <summary>Redirects are followed here rather than by .NET, to control where they lead.</summary>
    internal static SocketsHttpHandler CreateHandler() => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(30),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    };

    public void Dispose()
    {
        if (_ownsClient)
        {
            _client.Dispose();
        }
    }

    public async ValueTask<IGitConnection> ConnectAsync(GitService service, CancellationToken cancellationToken)
    {
        try
        {
            return await OpenAsync(service, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (_credentials?.IsShownBy(e) == true)
        {
            throw _credentials.Redact(e);
        }
    }

    private async ValueTask<Connection> OpenAsync(GitService service, CancellationToken cancellationToken)
    {
        var name = service == GitService.ReceivePack ? "git-receive-pack" : "git-upload-pack";
        var suffix = $"{InfoRefs}?service={name}";
        var requested = new Uri(_repository.AbsoluteUri.TrimEnd('/') + suffix);
        var (response, location) = await GetAsync(requested, service, cancellationToken).ConfigureAwait(false);
        try
        {
            // As in Git, a redirect must lead to the same page of another repository, whose URL is then used.
            if (!location.AbsoluteUri.EndsWith(suffix, StringComparison.Ordinal))
            {
                throw new GitHttpException(
                    $"{Show(requested)} redirects to {Show(location)}, which is not a Git repository. The server may be asking to sign in.");
            }

            await ThrowIfUnexpectedAsync(response, location, $"application/x-{name}-advertisement", cancellationToken).ConfigureAwait(false);
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var advertisement = PipeReader.Create(stream);
            if (service != GitService.UploadPack || !await FetchSession.IsVersion2Async(advertisement, cancellationToken).ConfigureAwait(false))
            {
                await ReadServiceAsync(advertisement, name, cancellationToken).ConfigureAwait(false);
            }

            var endpoint = new Uri($"{location.AbsoluteUri[..^suffix.Length]}/{name}");
            return new Connection(this, response, advertisement, endpoint, service, name);
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    private async ValueTask<(HttpResponseMessage Response, Uri Location)> GetAsync(Uri requested, GitService service, CancellationToken cancellationToken)
    {
        var location = requested;
        for (var redirects = 0; ; redirects++)
        {
            using var request = CreateRequest(HttpMethod.Get, location);
            AddProtocolVersion(request, service);
            request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
            var response = await SendAsync(request, cancellationToken).ConfigureAwait(false);

            // The client of the application can have followed redirects by itself.
            var reached = response.RequestMessage?.RequestUri ?? location;
            if (!IsRedirect(response.StatusCode) || response.Headers.Location is not { } next)
            {
                if (!IsSafeRedirect(location, reached))
                {
                    response.Dispose();
                    throw CreateUnsafeRedirectException(location, reached);
                }

                // .NET removes the credentials when it follows a redirect, even on the same server.
                if (response.StatusCode != HttpStatusCode.Unauthorized
                    || reached == location
                    || !CanSendCredentials(reached)
                    || redirects == MaxRedirects)
                {
                    return (response, reached);
                }

                response.Dispose();
                location = reached;
                continue;
            }

            response.Dispose();
            next = new Uri(reached, next);
            if (redirects == MaxRedirects)
            {
                throw new GitHttpException($"{Show(requested)} redirects too many times.");
            }

            if (!IsSafeRedirect(location, reached) || !IsSafeRedirect(reached, next))
            {
                throw CreateUnsafeRedirectException(location, next);
            }

            location = next;
        }
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, Uri uri)
    {
        var request = new HttpRequestMessage(method, uri);
        request.Headers.UserAgent.Add(UserAgent);

        // The credentials were given for one server: no other receives them, even if this one says so.
        if (CanSendCredentials(uri))
        {
            request.Headers.Authorization = _credentials!.Header;
        }
        else if (!IsSameOrigin(uri, _repository) && _client.DefaultRequestHeaders.NonValidated.Contains("Authorization"))
        {
            request.Dispose();
            throw new GitHttpException(
                $"The repository redirects to {Show(uri)}, which would receive the default Authorization header of the HTTP client.");
        }

        return request;
    }

    private bool CanSendCredentials(Uri uri) => _credentials is not null && IsSameOrigin(uri, _repository);

    private Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

    private static bool IsSameOrigin(Uri left, Uri right) =>
        Uri.Compare(left, right, UriComponents.SchemeAndServer, UriFormat.SafeUnescaped, StringComparison.OrdinalIgnoreCase) == 0;

    private static bool IsRedirect(HttpStatusCode status) => status
        is HttpStatusCode.MovedPermanently
        or HttpStatusCode.Found
        or HttpStatusCode.SeeOther
        or HttpStatusCode.TemporaryRedirect
        or HttpStatusCode.PermanentRedirect;

    private bool IsAllowedScheme(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttps || (_allowUnencryptedHttp && uri.Scheme == Uri.UriSchemeHttp);

    /// <summary>Whether the scheme is allowed and, even if HTTP is, whether an encrypted connection stays so.</summary>
    private bool IsSafeRedirect(Uri from, Uri to) =>
        IsAllowedScheme(to) && (from.Scheme != Uri.UriSchemeHttps || to.Scheme == Uri.UriSchemeHttps);

    private static GitHttpException CreateUnsafeRedirectException(Uri from, Uri to) =>
        new($"{Show(from)} redirects to {Show(to)}, which is not encrypted. The redirect was not followed.");

    /// <summary>The URL without user, query or fragment, any of which can hold a secret.</summary>
    private static string Show(Uri uri) =>
        UntrustedText.Neutralize(uri.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped));

    private async ValueTask ThrowIfUnexpectedAsync(
        HttpResponseMessage response, Uri uri, string contentType, CancellationToken cancellationToken)
    {
        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new GitHttpException(
                await DescribeErrorAsync(response, uri, cancellationToken).ConfigureAwait(false), response.StatusCode);
        }

        if (!string.Equals(response.Content.Headers.ContentType?.MediaType, contentType, StringComparison.OrdinalIgnoreCase))
        {
            throw new GitHttpException($"{Show(uri)} did not answer as a Git server. Check the URL and the credentials.");
        }
    }

    private async ValueTask<string> DescribeErrorAsync(HttpResponseMessage response, Uri uri, CancellationToken cancellationToken)
    {
        var reason = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized when CanSendCredentials(uri) => "the credentials were refused",
            HttpStatusCode.Unauthorized when _credentials is not null =>
                "credentials are required, but they are not sent after a redirect to another server",
            HttpStatusCode.Unauthorized => "credentials are required",
            HttpStatusCode.NonAuthoritativeInformation => "the server asks to sign in, so the credentials are missing or refused",
            HttpStatusCode.Forbidden => "access is denied",
            HttpStatusCode.NotFound => "the repository does not exist, or the credentials do not give access to it",
            _ when IsRedirect(response.StatusCode) => "a redirect is not accepted here",
            _ => "the request failed",
        };
        var message = $"{Show(uri)}: {reason} (HTTP {(int)response.StatusCode}).";
        if (response.Content.Headers.ContentType?.MediaType != "text/plain")
        {
            return message;
        }

        try
        {
            // Servers such as GitHub explain the reason in plain text.
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var margin = _credentials?.MaxSecretLength ?? 0;
            var buffer = new byte[MaxErrorLength + margin];
            var length = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
            var text = Encoding.UTF8.GetString(buffer, 0, length);
            text = _credentials?.Redact(text) ?? text;
            if (length == buffer.Length)
            {
                // The end can be the start of a secret, which is not recognized.
                text = text[..Math.Max(0, text.Length - margin)];
            }

            text = UntrustedText.Neutralize(text.Trim());
            return text.Length == 0 ? message : $"{message} The server says: {text}";
        }
        catch (Exception e) when (e is IOException or HttpRequestException)
        {
            return message;
        }
    }

    /// <summary>Asks for the protocol v2, which only exists for reading. Servers that do not know it ignore the header.</summary>
    private static void AddProtocolVersion(HttpRequestMessage request, GitService service)
    {
        if (service == GitService.UploadPack)
        {
            request.Headers.Add("Git-Protocol", "version=2");
        }
    }

    /// <summary>Reads the lines that HTTP adds before the advertisement, except in protocol v2.</summary>
    private static async ValueTask ReadServiceAsync(PipeReader advertisement, string name, CancellationToken cancellationToken)
    {
        var reader = new PacketReader(advertisement);
        var service = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        if (service.Type != PacketType.Data
            || !service.Line.SequenceEqual(Encoding.ASCII.GetBytes($"# service={name}"))
            || (await reader.ReadAsync(cancellationToken).ConfigureAwait(false)).Type != PacketType.Flush)
        {
            throw new GitInvalidDataException("The server did not announce the service that was requested.");
        }
    }

    private sealed class Connection(
        HttpTransport transport, HttpResponseMessage advertisementResponse, PipeReader advertisement, Uri uri, GitService service, string name) : IGitConnection
    {
        private HttpResponseMessage? _response = advertisementResponse;
        private PipeReader? _reader = advertisement;

        public PipeReader Advertisement { get; } = advertisement;

        public async ValueTask<PipeReader> ExchangeAsync(
            Func<PipeWriter, CancellationToken, ValueTask> writeRequest, CancellationToken cancellationToken)
        {
            try
            {
                return await SendAsync(writeRequest, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (transport._credentials?.IsShownBy(e) == true)
            {
                throw transport._credentials.Redact(e);
            }
        }

        public ValueTask DisposeAsync()
        {
            Release();
            return ValueTask.CompletedTask;
        }

        private void Release()
        {
            _reader?.Complete();
            _response?.Dispose();
            (_reader, _response) = (null, null);
        }

        private async ValueTask<PipeReader> SendAsync(
            Func<PipeWriter, CancellationToken, ValueTask> writeRequest, CancellationToken cancellationToken)
        {
            // An unfinished response would occupy a network connection, whose number can be limited.
            Release();
            using var request = transport.CreateRequest(HttpMethod.Post, uri);
            AddProtocolVersion(request, service);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue($"application/x-{name}-result"));
            request.Content = new RequestContent(writeRequest, $"application/x-{name}-request");
            var response = await transport.SendAsync(request, cancellationToken).ConfigureAwait(false);
            _response = response;

            // If the client of the application followed a redirect, the answer does not concern what was sent.
            if (response.RequestMessage is { } answered && (answered.Method != HttpMethod.Post || answered.RequestUri != uri))
            {
                throw new GitHttpException($"{Show(uri)} redirected an upload. The redirect is not accepted.");
            }

            await transport.ThrowIfUnexpectedAsync(response, uri, $"application/x-{name}-result", cancellationToken).ConfigureAwait(false);
            var result = PipeReader.Create(await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false));
            _reader = result;
            return result;
        }
    }

    /// <summary>A body written directly to the network, and only once.</summary>
    private sealed class RequestContent : HttpContent
    {
        private readonly Func<PipeWriter, CancellationToken, ValueTask> _write;
        private bool _isSent;

        public RequestContent(Func<PipeWriter, CancellationToken, ValueTask> write, string contentType)
        {
            _write = write;
            Headers.ContentType = new MediaTypeHeaderValue(contentType);
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            if (_isSent)
            {
                throw new GitHttpException("The server redirected a request that cannot be sent twice.");
            }

            _isSent = true;
            var output = PipeWriter.Create(stream, new StreamPipeWriterOptions(leaveOpen: true));
            await _write(output, cancellationToken).ConfigureAwait(false);
            await output.CompleteAsync().ConfigureAwait(false);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
