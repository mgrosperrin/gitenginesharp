namespace GitEngineSharp.Client.Tests.Http;

public class GitCredentialsTests
{
    [Fact]
    public void Headers_follow_the_standards()
    {
        Assert.Equal("Basic w6k6cDpAw6A=", GitCredentials.Basic("\u00e9", "p:@\u00e0").Header.ToString());
        Assert.Equal("Bearer a.b-c_d~e+f/g=", GitCredentials.Bearer("a.b-c_d~e+f/g=").Header.ToString());
    }

    [Fact]
    public void Text_never_shows_the_secret()
    {
        Assert.Equal("Basic credentials (hidden)", GitCredentials.Basic("user", "secret").ToString());
        Assert.Equal("Bearer credentials (hidden)", $"{GitCredentials.Bearer("secret")}");
    }

    [Theory]
    [InlineData("us:er", "secret")]
    [InlineData("us\ner", "secret")]
    [InlineData("user", "secret\r\nHost: evil")]
    [InlineData("user", "")]
    public void Invalid_basic_values_are_refused_without_being_shown(string user, string password)
    {
        var error = Assert.Throws<ArgumentException>(() => GitCredentials.Basic(user, password));

        Assert.DoesNotContain("secret", error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("secret\r\nHost: evil")]
    [InlineData("secret token")]
    [InlineData("secr\u00e9t")]
    [InlineData("")]
    public void Invalid_tokens_are_refused_without_being_shown(string token)
    {
        var error = Assert.Throws<ArgumentException>(() => GitCredentials.Bearer(token));

        Assert.DoesNotContain("secr", error.ToString(), StringComparison.Ordinal);
    }
}
