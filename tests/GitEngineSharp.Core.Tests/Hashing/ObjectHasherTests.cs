using System.Security.Cryptography;
using System.Text;
using GitEngineSharp.Hashing;

namespace GitEngineSharp.Core.Tests.Hashing;

public class ObjectHasherTests
{
    // FIPS 180 test vectors.
    [Theory]
    [InlineData(GitHashAlgorithm.Sha1, "", "da39a3ee5e6b4b0d3255bfef95601890afd80709")]
    [InlineData(GitHashAlgorithm.Sha1, "abc", "a9993e364706816aba3e25717850c26c9cd0d89d")]
    [InlineData(GitHashAlgorithm.Sha1, "abcdbcdecdefdefgefghfghighijhijkijkljklmklmnlmnomnopnopq", "84983e441c3bd26ebaae4aa1f95129e5e54670f1")]
    [InlineData(GitHashAlgorithm.Sha256, "", "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855")]
    [InlineData(GitHashAlgorithm.Sha256, "abc", "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")]
    [InlineData(GitHashAlgorithm.Sha256, "abcdbcdecdefdefgefghfghighijhijkijkljklmklmnlmnomnopnopq", "248d6a61d20638b8e5c026930c3e6039a33ce45964ff2167f6ecedd419db06c1")]
    public void Matches_the_official_vectors(GitHashAlgorithm algorithm, string text, string expected) =>
        Assert.Equal(expected, Hash(algorithm, Encoding.ASCII.GetBytes(text)).ToString());

    [Theory]
    [InlineData(GitHashAlgorithm.Sha1, "34aa973cd4c4daa4f61eeb2bdbad27316534016f")]
    [InlineData(GitHashAlgorithm.Sha256, "cdc76e5c9914fb9281a1c7e284d73e67f1809a48a497200e046d39ccc7112cd0")]
    public void Matches_the_official_long_vector(GitHashAlgorithm algorithm, string expected)
    {
        var data = new byte[1_000_000];
        data.AsSpan().Fill((byte)'a');

        Assert.Equal(expected, Hash(algorithm, data).ToString());
    }

    [Fact]
    public void Sha1_matches_the_platform_for_every_length_and_alignment()
    {
        var data = new byte[1100];
        new Random(1).NextBytes(data);
        using var hasher = new ObjectHasher(GitHashAlgorithm.Sha1);
        for (var length = 0; length <= data.Length; length++)
        {
            var content = data.AsSpan(data.Length - length);
            hasher.Append(content);

            Assert.Equal(new ObjectId(PlatformSha1(content)), hasher.Finish());
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(63)]
    [InlineData(64)]
    [InlineData(65)]
    [InlineData(511)]
    [InlineData(513)]
    [InlineData(4096)]
    public void Sha1_does_not_depend_on_how_data_is_split(int size)
    {
        var data = new byte[20_000];
        new Random(2).NextBytes(data);
        using var hasher = new ObjectHasher(GitHashAlgorithm.Sha1);
        foreach (var chunk in data.Chunk(size))
        {
            hasher.Append(chunk);
        }

        Assert.Equal(new ObjectId(PlatformSha1(data)), hasher.Finish());
    }

    [Theory]
    [InlineData(CollisionSamples.Shattered1)]
    [InlineData(CollisionSamples.Shattered2)]
    [InlineData(CollisionSamples.Shambles1)]
    [InlineData(CollisionSamples.Shambles2)]
    public void Sha1_collisions_are_refused_wherever_they_end(string sample)
    {
        var collision = Convert.FromHexString(sample);
        using var hasher = new ObjectHasher(GitHashAlgorithm.Sha1);

        // Followed by enough blocks to go through both the single-block and the eight-block code.
        for (var blocks = 0; blocks <= 16; blocks++)
        {
            hasher.Append([.. collision, .. new byte[blocks * 64]]);

            Assert.Throws<GitHashCollisionException>(() => hasher.Finish());
        }
    }

    [Theory]
    [InlineData(CollisionSamples.Shattered1)]
    [InlineData(CollisionSamples.Shambles2)]
    public void Sha1_collisions_are_refused_when_data_arrives_byte_by_byte(string sample)
    {
        using var hasher = new ObjectHasher(GitHashAlgorithm.Sha1);
        foreach (var value in Convert.FromHexString(sample))
        {
            hasher.Append([value]);
        }

        Assert.Throws<GitHashCollisionException>(() => hasher.Finish());
    }

    [Fact]
    public void Hasher_is_reusable_after_a_collision()
    {
        using var hasher = new ObjectHasher(GitHashAlgorithm.Sha1);
        hasher.Append(Convert.FromHexString(CollisionSamples.Shattered1));
        Assert.Throws<GitHashCollisionException>(() => hasher.Finish());

        hasher.Append("abc"u8);

        Assert.Equal("a9993e364706816aba3e25717850c26c9cd0d89d", hasher.Finish().ToString());
    }

    [Theory]
    [InlineData(GitHashAlgorithm.Sha1)]
    [InlineData(GitHashAlgorithm.Sha256)]
    public void Reset_forgets_previous_data(GitHashAlgorithm algorithm)
    {
        using var hasher = new ObjectHasher(algorithm);
        hasher.Append(Convert.FromHexString(CollisionSamples.Shattered1));

        hasher.Reset();
        hasher.Append("abc"u8);

        Assert.Equal(Hash(algorithm, "abc"u8), hasher.Finish());
    }

    [Fact]
    public void Collision_samples_really_collide()
    {
        Assert.Equal(PlatformSha1(Convert.FromHexString(CollisionSamples.Shattered1)), PlatformSha1(Convert.FromHexString(CollisionSamples.Shattered2)));
        Assert.Equal(PlatformSha1(Convert.FromHexString(CollisionSamples.Shambles1)), PlatformSha1(Convert.FromHexString(CollisionSamples.Shambles2)));
    }

    [Fact]
    public void Ordinary_content_is_not_mistaken_for_a_collision()
    {
        var data = new byte[8 * 1024 * 1024];
        new Random(3).NextBytes(data);

        Assert.Equal(new ObjectId(PlatformSha1(data)), Hash(GitHashAlgorithm.Sha1, data));
    }

    private static ObjectId Hash(GitHashAlgorithm algorithm, ReadOnlySpan<byte> data)
    {
        using var hasher = new ObjectHasher(algorithm);
        hasher.Append(data);
        return hasher.Finish();
    }

#pragma warning disable CA5350 // The platform's SHA-1 is only the reference to compare with.
    private static byte[] PlatformSha1(ReadOnlySpan<byte> data) => SHA1.HashData(data);
#pragma warning restore CA5350
}
