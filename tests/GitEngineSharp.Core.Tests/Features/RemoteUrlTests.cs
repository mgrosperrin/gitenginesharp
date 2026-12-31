using GitEngineSharp.Features;

namespace GitEngineSharp.Core.Tests.Features;

public class RemoteUrlTests
{
    // Observed with "git ls-remote" 2.43.
    [Theory]
    [InlineData("https://example.com/a.git", null)]
    [InlineData("http://example.com/a.git", null)]
    [InlineData("https://user:p:w@example.com/a:b", null)]
    [InlineData("ssh://h/p", GitFeature.SshTransport)]
    [InlineData("git+ssh://h/p", GitFeature.SshTransport)]
    [InlineData("ssh+git://h/p", GitFeature.SshTransport)]
    [InlineData("git@github.com:o/r.git", GitFeature.SshTransport)]
    [InlineData("host:path", GitFeature.SshTransport)]
    [InlineData("[h]:p", GitFeature.SshTransport)]
    [InlineData("a_b::c", GitFeature.SshTransport)]
    [InlineData("+a::x", GitFeature.SshTransport)]
    [InlineData(".a::x", GitFeature.SshTransport)]
    [InlineData(":x", GitFeature.SshTransport)]
    [InlineData("git://h/p", GitFeature.GitProtocolTransport)]
    [InlineData("ext::sh -c x", GitFeature.RemoteHelper)]
    [InlineData("x-y::https://h/p", GitFeature.RemoteHelper)]
    [InlineData("::x", GitFeature.RemoteHelper)]
    [InlineData("foo://h/p", GitFeature.RemoteHelper)]
    [InlineData("HTTPS://h/p", GitFeature.RemoteHelper)]
    [InlineData("SSH://h/p", GitFeature.RemoteHelper)]
    [InlineData("file:///p", GitFeature.LocalTransport)]
    [InlineData("/p", GitFeature.LocalTransport)]
    [InlineData("./h:p", GitFeature.LocalTransport)]
    [InlineData("h/x:p", GitFeature.LocalTransport)]
    [InlineData("p", GitFeature.LocalTransport)]
    [InlineData("", GitFeature.LocalTransport)]
    public void Transport_is_the_one_git_would_use(string url, GitFeature? expected)
    {
        var support = new OperationSupport(new GitRepositoryOptions());

        RemoteUrl.CheckTransport(url, support);

        Assert.Equal(expected, RemoteUrl.GetUnsupportedTransport(url));
        Assert.Equal(expected is null, support.IsSupported);
        if (expected is not null)
        {
            Assert.Equal(expected, Assert.Throws<GitFeatureNotSupportedException>(support.ThrowIfUnsupported).Feature);
        }
    }

    [Theory]
    [InlineData("c:/x")]
    [InlineData("C:\\x")]
    public void A_single_letter_is_a_drive_only_on_windows(string url) =>
        Assert.Equal(
            OperatingSystem.IsWindows() ? GitFeature.LocalTransport : GitFeature.SshTransport,
            RemoteUrl.GetUnsupportedTransport(url));

    [Theory]
    [InlineData("ssh://user:secret@h/p", "ssh://h/p")]
    [InlineData("ssh://secret@h:22/p", "ssh://h:22/p")]
    [InlineData("foo://user:sec/ret@h/p", "foo://h/p")]
    [InlineData("foo://user:sec?ret@h/p", "foo://...")]
    [InlineData("foo://user:sec@ret@h/p", "foo://h/p")]
    [InlineData("foo://h/p?token=secret", "foo://h/p")]
    [InlineData("foo://h/p#secret", "foo://h/p")]
    [InlineData("foo::https://user:secret@h/p", "foo::...")]
    [InlineData("ext::sh -c secret", "ext::...")]
    [InlineData("secret@h:p", "h:p")]
    [InlineData("foo://h/p?token=ab@secret", "foo://...")]
    [InlineData("foo://h/p#k=ab@secret", "foo://...")]
    [InlineData("h:p?ab@secret", "...")]
    [InlineData("", "")]
    public void Credentials_are_never_shown(string url, string expected)
    {
        var support = new OperationSupport(new GitRepositoryOptions());
        RemoteUrl.CheckTransport(url, support);

        Assert.Equal(expected, RemoteUrl.RemoveCredentials(url));
        Assert.DoesNotContain("secret", Assert.Throws<GitFeatureNotSupportedException>(support.ThrowIfUnsupported).ToString(), StringComparison.Ordinal);
    }
}
