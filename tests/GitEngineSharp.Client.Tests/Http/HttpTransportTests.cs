using System.Collections.Concurrent;
using System.Net;
using System.Text;
using GitEngineSharp.Http;
using GitEngineSharp.Objects;
using GitEngineSharp.Protocol;
using GitEngineSharp.Tests;
using Microsoft.AspNetCore.Http;

namespace GitEngineSharp.Client.Tests.Http;

public class HttpTransportTests
{
    private const string Secret = "s3cr3t-token";
    private const string InfoRefs = "/repo/info/refs";

    private static readonly GitCredentials Credentials = GitCredentials.Basic("user", Secret);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(GitHashAlgorithm.Sha1)]
    [InlineData(GitHashAlgorithm.Sha256)]
    public async Task Push_reaches_the_official_server(GitHashAlgorithm algorithm)
    {
        using var repository = new TestRepository(algorithm);
        await using var server = await TestServer.StartAsync(GitHttpBackend.Serve(repository));

        // Large enough to be sent in many pieces.
        var content = new byte[3_000_000];
        new Random(1).NextBytes(content);
        var files = new GitTreeBuilder(algorithm);
        files.AddFile("large", content);
        var tree = files.Build();
        var identity = new GitIdentity("A", "a@x", DateTimeOffset.UnixEpoch);
        var commit = GitCommit.Create(tree.Id, [], identity, identity, "m");

        var report = await PushAsync(server, server.Uri, commit, tree);

        Assert.Null(Assert.Single(report.Commands).Error);
        Assert.Equal(commit.Id.ToString(), repository.Git("rev-parse", "refs/heads/pushed"));
        repository.Git("fsck", "--strict", "--full");
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task Pack_is_received_from_the_official_server(bool knowsVersion2, bool announcesService)
    {
        using var repository = new TestRepository();
        repository.Git("commit", "-q", "--allow-empty", "-m", "first");
        var serve = GitHttpBackend.Serve(repository);
        await using var server = await TestServer.StartAsync(async context =>
        {
            Assert.Equal("version=2", context.Request.Headers["Git-Protocol"]);
            if (!knowsVersion2)
            {
                context.Request.Headers.Remove("Git-Protocol");
            }

            // GitHub announces the service even in v2, unlike Git.
            var output = context.Response.Body;
            using var response = new MemoryStream();
            context.Response.Body = response;
            await serve(context);
            context.Response.Body = output;
            if (announcesService && context.Request.Method == "GET")
            {
                await output.WriteAsync("001e# service=git-upload-pack\n0000"u8.ToArray());
            }

            await output.WriteAsync(response.ToArray());
        });
        using var client = TestServer.CreateClient();
        using var transport = new HttpTransport(new Uri(server.Uri, "repo"), null, new GitHttpOptions { HttpClient = client });
        await using var connection = await transport.ConnectAsync(GitService.UploadPack, Cancellation);
        var session = await FetchSession.OpenAsync(connection, Cancellation);

        var head = Assert.Single(await session.ListReferencesAsync(["HEAD"], Cancellation));
        var response = await session.FetchAsync(new FetchRequest { Wants = [head.Id!.Value], IsDone = true }, Cancellation);
        using var pack = new MemoryStream();
        await response.Pack!.CopyToAsync(pack, Cancellation);

        Assert.Equal(knowsVersion2, session is FetchSessionV2);
        using var copy = new TestRepository();
        copy.GitWithInput(pack.ToArray(), "index-pack", "--stdin", "--strict");
        Assert.Equal("commit", copy.Git("cat-file", "-t", $"{head.Id}"));
    }

    [Fact]
    public async Task Unfinished_answers_do_not_occupy_connections()
    {
        using var repository = new TestRepository();
        repository.Git("commit", "-q", "--allow-empty", "-m", "first");
        await using var server = await TestServer.StartAsync(async context =>
        {
            context.Request.Headers.Remove("Git-Protocol");
            await GitHttpBackend.Serve(repository)(context);

            // More than what is received in advance.
            if (context.Request.Method == "POST")
            {
                await context.Response.Body.WriteAsync(new byte[10_000_000], context.RequestAborted);
            }
        });
        using var client = TestServer.CreateClient(maxConnections: 1);
        using var transport = new HttpTransport(new Uri(server.Uri, "repo"), null, new GitHttpOptions { HttpClient = client });
        await using var connection = await transport.ConnectAsync(GitService.UploadPack, Cancellation);
        var session = await FetchSession.OpenAsync(connection, Cancellation);
        var head = ObjectId.Parse(repository.Git("rev-parse", "HEAD"));

        for (var i = 0; i < 3; i++)
        {
            await session.FetchAsync(new FetchRequest { Wants = [head], Haves = [head] }, Cancellation).AsTask()
                .WaitAsync(TimeSpan.FromSeconds(20), Cancellation);
        }
    }

    [Theory]
    [InlineData(401, "credentials were refused")]
    [InlineData(403, "access is denied")]
    [InlineData(404, "does not exist")]
    [InlineData(500, "the request failed")]
    public async Task Refusals_are_explained_without_the_secret(int status, string expected)
    {
        await using var server = await TestServer.StartAsync(async context =>
        {
            context.Response.StatusCode = status;
            context.Response.ContentType = "text/plain; charset=utf-8";
            await context.Response.WriteAsync($"No\u001b[2J way {context.Request.Headers.Authorization} {Secret}\n");
        });

        var error = await Assert.ThrowsAsync<GitHttpException>(() => ConnectAsync(server, Credentials));

        Assert.Equal((HttpStatusCode)status, error.StatusCode);
        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
        Assert.EndsWith("The server says: No?[2J way Basic *** ***", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Truncated_explanation_never_shows_a_part_of_the_secret()
    {
        for (var padding = 1980; padding < 2120; padding++)
        {
            var text = $"{Secret} {new string('x', padding)}{Secret}{new string('y', 200)}";
            await using var server = await TestServer.StartAsync(async context =>
            {
                context.Response.StatusCode = 401;
                context.Response.ContentType = "text/plain";
                await context.Response.WriteAsync(text);
            });

            var error = await Assert.ThrowsAsync<GitHttpException>(() => ConnectAsync(server, Credentials));

            Assert.Contains("The server says: *** xxx", error.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("s3c", error.ToString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Secret_sent_back_in_a_redirect_is_not_shown()
    {
        await using var server = await TestServer.StartAsync(context =>
        {
            if (context.Request.Path.StartsWithSegments("/repo", StringComparison.Ordinal))
            {
                context.Response.Redirect($"/x/{Secret}");
            }

            return Task.CompletedTask;
        });

        var error = await Assert.ThrowsAsync<GitHttpException>(() => ConnectAsync(server, Credentials));

        Assert.Contains("/x/***", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Secret_sent_back_in_an_invalid_header_is_not_shown()
    {
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var answering = Task.Run(
            async () =>
            {
                using var client = await listener.AcceptTcpClientAsync(Cancellation);
                await client.GetStream().ReadAtLeastAsync(new byte[4096], 1, cancellationToken: Cancellation);
                await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nBad {Secret}\r\n\r\n"), Cancellation);
            },
            Cancellation);
        using var transport = new HttpTransport(
            new Uri($"http://{listener.LocalEndpoint}/repo"), Credentials, new GitHttpOptions { AllowUnencryptedHttp = true });

        var error = await Assert.ThrowsAsync<HttpRequestException>(async () => await transport.ConnectAsync(GitService.ReceivePack, Cancellation));

        await answering;
        Assert.DoesNotContain(Secret, error.ToString(), StringComparison.Ordinal);
        Assert.Contains("***", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Missing_credentials_are_explained()
    {
        await using var server = await TestServer.StartAsync(context =>
        {
            context.Response.StatusCode = 401;
            return Task.CompletedTask;
        });

        Assert.Contains("credentials are required", (await Assert.ThrowsAsync<GitHttpException>(() => ConnectAsync(server, null))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Refusal_of_the_upload_is_reported()
    {
        await using var server = await TestServer.StartAsync(async context =>
        {
            if (context.Request.Method == "GET")
            {
                await AdvertiseAsync(context);
            }
            else
            {
                context.Response.StatusCode = 403;
            }
        });

        var error = await Assert.ThrowsAsync<GitHttpException>(() => ExchangeAsync(server));

        Assert.Equal(HttpStatusCode.Forbidden, error.StatusCode);
    }

    [Fact]
    public async Task Redirect_on_the_same_server_is_followed_and_kept()
    {
        var requests = new ConcurrentQueue<string>();
        await using var server = await TestServer.StartAsync(async context =>
        {
            requests.Enqueue($"{context.Request.Method} {context.Request.Path} {context.Request.Headers.Authorization}");
            if (context.Request.Path.StartsWithSegments("/repo", StringComparison.Ordinal))
            {
                context.Response.Redirect($"/moved{context.Request.Path}{context.Request.QueryString}");
            }
            else
            {
                await AnswerAsync(context);
            }
        });

        await ExchangeAsync(server);

        Assert.Equal(
            [$"GET {InfoRefs} {Credentials.Header}", $"GET /moved{InfoRefs} {Credentials.Header}", $"POST /moved/repo/git-receive-pack {Credentials.Header}"],
            requests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Credentials_are_never_sent_to_another_server(bool automaticRedirects)
    {
        var received = new ConcurrentQueue<string>();
        await using var other = await TestServer.StartAsync(async context =>
        {
            received.Enqueue($"{context.Request.Method}{context.Request.Headers.Authorization}");
            await AnswerAsync(context);
        });
        await using var server = await TestServer.StartAsync(context =>
        {
            context.Response.Redirect($"{other.Uri.AbsoluteUri.TrimEnd('/')}{context.Request.Path}{context.Request.QueryString}");
            return Task.CompletedTask;
        });
        using var client = automaticRedirects ? TestServer.CreateRedirectingClient() : TestServer.CreateClient();

        await ExchangeAsync(server, client);

        Assert.Equal(["GET", "POST"], received);
    }

    [Fact]
    public async Task Default_authorization_of_the_client_is_never_sent_to_another_server()
    {
        var received = 0;
        await using var other = await TestServer.StartAsync(async context =>
        {
            Interlocked.Increment(ref received);
            await AnswerAsync(context);
        });
        await using var server = await TestServer.StartAsync(context =>
        {
            context.Response.Redirect($"{other.Uri.AbsoluteUri.TrimEnd('/')}{context.Request.Path}{context.Request.QueryString}");
            return Task.CompletedTask;
        });
        using var client = TestServer.CreateClient();
        client.DefaultRequestHeaders.Add("Authorization", "Bearer application");

        await Assert.ThrowsAsync<GitHttpException>(() => ExchangeAsync(server, client));

        Assert.Equal(0, received);
    }

    [Fact]
    public async Task Credentials_are_sent_again_if_the_client_followed_a_redirect_on_the_same_server()
    {
        // GitLab does this for a URL without ".git".
        await using var server = await TestServer.StartAsync(async context =>
        {
            if (context.Request.Path == InfoRefs)
            {
                context.Response.Redirect($"/repo.git/info/refs{context.Request.QueryString}");
            }
            else if (context.Request.Headers.Authorization.Count == 0)
            {
                context.Response.StatusCode = 401;
            }
            else
            {
                await AnswerAsync(context);
            }
        });
        using var client = TestServer.CreateRedirectingClient();

        await ExchangeAsync(server, client);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Redirect_to_an_unencrypted_address_is_refused(bool automaticRedirects)
    {
        var received = 0;
        await using var other = await TestServer.StartAsync(
            async context =>
            {
                Interlocked.Increment(ref received);
                await AnswerAsync(context);
            },
            encrypted: false);
        await using var server = await TestServer.StartAsync(context =>
        {
            context.Response.Redirect($"{other.Uri.AbsoluteUri.TrimEnd('/')}{context.Request.Path}{context.Request.QueryString}");
            return Task.CompletedTask;
        });
        using var client = automaticRedirects ? TestServer.CreateRedirectingClient() : TestServer.CreateClient();
        foreach (var allowed in new[] { false, true })
        {
            using var transport = new HttpTransport(
                new Uri(server.Uri, "repo"), Credentials, new GitHttpOptions { HttpClient = client, AllowUnencryptedHttp = allowed });

            await Assert.ThrowsAsync<GitHttpException>(async () => await transport.ConnectAsync(GitService.ReceivePack, Cancellation));
        }

        Assert.Equal(0, received);
    }

    [Theory]
    [InlineData("/sign-in?token=leak", "not a Git repository")]
    [InlineData("/repo/info/refs?service=git-receive-pack", "too many times")]
    public async Task Redirects_that_lead_nowhere_are_refused(string location, string expected)
    {
        await using var server = await TestServer.StartAsync(async context =>
        {
            if (context.Request.Path == "/sign-in")
            {
                await context.Response.WriteAsync("<html>");
            }
            else
            {
                context.Response.Redirect(location);
            }
        });

        var error = await Assert.ThrowsAsync<GitHttpException>(() => ConnectAsync(server, Credentials));

        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("leak", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(302)]
    [InlineData(307)]
    [InlineData(308)]
    public async Task Upload_is_never_redirected(int status)
    {
        var uploads = 0;
        await using var server = await TestServer.StartAsync(async context =>
        {
            if (context.Request.Method == "POST" && Interlocked.Increment(ref uploads) == 1)
            {
                await context.Request.Body.CopyToAsync(Stream.Null);
                context.Response.StatusCode = status;
                context.Response.Headers.Location = context.Request.Path.Value;
            }
            else
            {
                await AnswerAsync(context);
            }
        });
        using var redirecting = TestServer.CreateRedirectingClient();

        Assert.Contains("redirect", (await Assert.ThrowsAsync<GitHttpException>(() => ExchangeAsync(server))).Message, StringComparison.Ordinal);
        uploads = 0;
        await Assert.ThrowsAnyAsync<GitException>(() => ExchangeAsync(server, redirecting));
    }

    [Fact]
    public async Task Redirect_cannot_forge_the_result_of_an_upload()
    {
        await using var server = await TestServer.StartAsync(async context =>
        {
            if (context.Request.Path == "/forged")
            {
                context.Response.ContentType = "application/x-git-receive-pack-result";
                await context.Response.WriteAsync("0000");
            }
            else if (context.Request.Method == "POST")
            {
                await context.Request.Body.CopyToAsync(Stream.Null);
                context.Response.Redirect("/forged");
            }
            else
            {
                await AdvertiseAsync(context);
            }
        });
        using var client = TestServer.CreateRedirectingClient();

        var error = await Assert.ThrowsAsync<GitHttpException>(() => ExchangeAsync(server, client));

        Assert.Contains("redirected an upload", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Response_of_an_ordinary_site_is_refused()
    {
        await using var server = await TestServer.StartAsync(context => context.Response.WriteAsync("<html>"));

        Assert.Contains("did not answer as a Git server", (await Assert.ThrowsAsync<GitHttpException>(() => ConnectAsync(server, null))).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("001e# service=git-upload-pack\n0000")]
    [InlineData("001f# service=git-receive-pack\n0004")]
    [InlineData("0000")]
    [InlineData("")]
    public async Task Wrong_service_is_refused(string body)
    {
        await using var server = await TestServer.StartAsync(async context =>
        {
            context.Response.ContentType = "application/x-git-receive-pack-advertisement";
            await context.Response.WriteAsync(body);
        });

        await Assert.ThrowsAsync<GitInvalidDataException>(() => ConnectAsync(server, null));
    }

    [Fact]
    public async Task Connection_lost_during_the_upload_is_an_error()
    {
        await using var server = await TestServer.StartAsync(async context =>
        {
            if (context.Request.Method == "GET")
            {
                await AdvertiseAsync(context);
                return;
            }

            await context.Request.Body.ReadExactlyAsync(new byte[1000]);
            context.Abort();
        });

        await Assert.ThrowsAnyAsync<HttpRequestException>(() => ExchangeAsync(server));
    }

    [Fact]
    public async Task Connection_lost_during_the_answer_is_an_error()
    {
        await using var server = await TestServer.StartAsync(async context =>
        {
            if (context.Request.Method == "GET")
            {
                await AdvertiseAsync(context);
                return;
            }

            await context.Request.Body.CopyToAsync(Stream.Null);
            context.Response.ContentType = "application/x-git-receive-pack-result";
            await context.Response.WriteAsync("00");
            await context.Response.Body.FlushAsync();
            context.Abort();
        });

        // The type depends on whether the start of the answer was read before the end of the connection.
        var error = await Assert.ThrowsAnyAsync<Exception>(() => ExchangeAsync(server));
        Assert.True(error is IOException or HttpRequestException, error.ToString());
    }

    [Fact]
    public async Task Upload_can_be_canceled()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        await using var server = await TestServer.StartAsync(async context =>
        {
            if (context.Request.Method == "GET")
            {
                await AdvertiseAsync(context);
                return;
            }

            await context.Request.Body.ReadExactlyAsync(new byte[1000]);
            await cancellation.CancelAsync();
            await Task.Delay(Timeout.Infinite, context.RequestAborted);
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ExchangeAsync(server, cancellationToken: cancellation.Token));
    }

    [Theory]
    [InlineData("http://example.com/a")]
    [InlineData("ftp://example.com/a")]
    [InlineData("a/b")]
    [InlineData("https://user:s3cr3t-token@example.com/a")]
    [InlineData("https://example.com/a?token=s3cr3t-token")]
    [InlineData("https://example.com/a#s3cr3t-token")]
    public void Unsuitable_urls_are_refused_without_being_shown(string url)
    {
        var error = Assert.Throws<ArgumentException>(() => new HttpTransport(new Uri(url, UriKind.RelativeOrAbsolute), null, new GitHttpOptions()));

        Assert.DoesNotContain(Secret, error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unencrypted_http_works_if_it_is_allowed()
    {
        await using var server = await TestServer.StartAsync(AnswerAsync, encrypted: false);
        using var transport = new HttpTransport(new Uri(server.Uri, "repo/"), null, new GitHttpOptions { AllowUnencryptedHttp = true });

        await using var connection = await transport.ConnectAsync(GitService.ReceivePack, Cancellation);

        Assert.Empty((await ReferenceAdvertisement.ReadAsync(new PacketReader(connection.Advertisement), Cancellation)).References);
    }

    private static async Task ConnectAsync(TestServer server, GitCredentials? credentials)
    {
        using var client = TestServer.CreateClient();
        using var transport = new HttpTransport(new Uri(server.Uri, "repo"), credentials, new GitHttpOptions { HttpClient = client });
        await using var connection = await transport.ConnectAsync(GitService.ReceivePack, Cancellation);
    }

    /// <summary>Connects, then sends more than what the buffers of the connection can hold.</summary>
    private static async Task ExchangeAsync(TestServer server, HttpClient? client = null, CancellationToken? cancellationToken = null)
    {
        using var ownClient = TestServer.CreateClient();
        using var transport = new HttpTransport(new Uri(server.Uri, "repo"), Credentials, new GitHttpOptions { HttpClient = client ?? ownClient });
        var cancellation = cancellationToken ?? Cancellation;
        await using var connection = await transport.ConnectAsync(GitService.ReceivePack, cancellation);
        var response = await connection.ExchangeAsync(
            async (output, cancellationToken) =>
            {
                for (var i = 0; i < 1000; i++)
                {
                    await output.WriteAsync(new byte[20_000], cancellationToken);
                }
            },
            cancellation);
        while (await response.ReadAsync(cancellation) is { IsCompleted: false } result)
        {
            response.AdvanceTo(result.Buffer.End);
        }
    }

    private static async Task<PushReport> PushAsync(TestServer server, Uri uri, GitCommit commit, GitTreeSnapshot tree)
    {
        using var client = TestServer.CreateClient();
        using var transport = new HttpTransport(new Uri(uri, "repo"), null, new GitHttpOptions { HttpClient = client });
        await using var connection = await transport.ConnectAsync(GitService.ReceivePack, Cancellation);
        var advertisement = await ReferenceAdvertisement.ReadAsync(new PacketReader(connection.Advertisement), Cancellation);
        var request = PushRequest.Create(
            advertisement, [new("refs/heads/pushed", ObjectId.Null(commit.Id.Algorithm), commit.Id)], [ObjectSource.FromObject(commit), .. tree.Objects]);
        return await PushReport.ReadAsync(
            await connection.ExchangeAsync(request.WriteAsync, Cancellation), request, new ServerMessages(), Cancellation);
    }

    private static async Task AnswerAsync(HttpContext context)
    {
        if (context.Request.Method == "GET")
        {
            await AdvertiseAsync(context);
            return;
        }

        await context.Request.Body.CopyToAsync(Stream.Null);
        context.Response.ContentType = "application/x-git-receive-pack-result";
        await context.Response.WriteAsync("0000");
    }

    private static async Task AdvertiseAsync(HttpContext context)
    {
        context.Response.ContentType = "application/x-git-receive-pack-advertisement";
        await context.Response.Body.WriteAsync(Encoding.ASCII.GetBytes(
            $"001f# service=git-receive-pack\n0000004b{new string('0', 40)} capabilities^{{}}\0report-status\n0000"));
    }
}
