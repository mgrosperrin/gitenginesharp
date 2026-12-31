namespace GitEngineSharp.Core.Tests;

public class GitPathTests
{
    [Fact]
    public void Equality_and_hash_code_depend_on_every_byte()
    {
        foreach (var length in new[] { 1, 2, 7, 8 })
        {
            var path = new GitPath(new byte[length]);
            Assert.Equal(path, new GitPath(new byte[length]));
            Assert.Equal(path.GetHashCode(), new GitPath(new byte[length]).GetHashCode());
            for (var i = 0; i < length; i++)
            {
                var bytes = new byte[length];
                bytes[i] = 1;

                Assert.NotEqual(path, new GitPath(bytes));
                Assert.NotEqual(path.GetHashCode(), new GitPath(bytes).GetHashCode());
            }
        }
    }

    [Fact]
    public void Text_is_stored_in_utf8_and_sorted_by_bytes()
    {
        GitPath path = "\u00e9";

        Assert.Equal([0xC3, 0xA9], path.Bytes.ToArray());
        Assert.Equal("\u00e9", path.ToString());
        Assert.True(path > "z");
        Assert.True(default(GitPath) == "");
        Assert.True(default(GitPath).IsEmpty);
    }
}
