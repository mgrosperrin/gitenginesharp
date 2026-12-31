using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using GitEngineSharp.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace GitEngineSharp.Client.Tests.Http;

/// <summary>A local HTTP or HTTPS server, whose certificate only <see cref="CreateClient"/> accepts.</summary>
internal sealed class TestServer : IAsyncDisposable
{
    // Creating a key is slow: all the servers share it.
    private static readonly X509Certificate2 Certificate = CreateCertificate();

    private readonly WebApplication _application;

    private TestServer(WebApplication application, Uri uri)
    {
        _application = application;
        Uri = uri;
    }

    public Uri Uri { get; }

    public static async Task<TestServer> StartAsync(RequestDelegate handler, bool encrypted = true)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(options =>
        {
            options.Limits.MaxRequestBodySize = null;
            options.Listen(IPAddress.Loopback, 0, listen =>
            {
                if (encrypted)
                {
                    listen.UseHttps(Certificate);
                }
            });
        });
        var application = builder.Build();
        application.Run(handler);
        await application.StartAsync();
        var address = application.Services.GetService(typeof(Microsoft.AspNetCore.Hosting.Server.IServer)) is Microsoft.AspNetCore.Hosting.Server.IServer server
            ? server.Features.Get<IServerAddressesFeature>()!.Addresses.Single()
            : throw new InvalidOperationException();
        return new TestServer(application, new Uri(address));
    }

    /// <summary>The same client as the one of the library, except for the certificates it accepts.</summary>
    public static HttpClient CreateClient(int maxConnections = int.MaxValue)
    {
        var handler = HttpTransport.CreateHandler();
        handler.MaxConnectionsPerServer = maxConnections;
        return CreateClient(handler);
    }

    /// <summary>A client with the default behavior of .NET, which follows redirects by itself.</summary>
    public static HttpClient CreateRedirectingClient() => CreateClient(new SocketsHttpHandler());

    private static HttpClient CreateClient(SocketsHttpHandler handler)
    {
        handler.SslOptions = new SslClientAuthenticationOptions
        {
            RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                Certificate.RawData.AsSpan().SequenceEqual(certificate!.GetRawCertData()),
        };
        return new HttpClient(handler);
    }

    public ValueTask DisposeAsync() => _application.DisposeAsync();

    private static X509Certificate2 CreateCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));

        // Windows and macOS need a key that was imported.
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), null);
    }
}
