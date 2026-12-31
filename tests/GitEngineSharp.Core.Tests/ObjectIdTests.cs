using System.Text;

namespace GitEngineSharp.Core.Tests;

public class ObjectIdTests
{
    private const string Sha1 = "0123456789abcdef0123456789abcdef01234567";
    private const string Sha256 = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    [Theory]
    [InlineData(Sha1, GitHashAlgorithm.Sha1, 20)]
    [InlineData(Sha256, GitHashAlgorithm.Sha256, 32)]
    public void Round_trips_through_every_representation(string hex, GitHashAlgorithm algorithm, int length)
    {
        var id = ObjectId.Parse(hex);
        var bytes = new byte[id.ByteLength];
        id.CopyTo(bytes);
        var ascii = new byte[hex.Length];
        id.CopyHexTo(ascii);

        Assert.Equal(algorithm, id.Algorithm);
        Assert.Equal(length, id.ByteLength);
        Assert.Equal(hex, id.ToString());
        Assert.Equal(hex, Encoding.ASCII.GetString(ascii));
        Assert.Equal(Convert.FromHexString(hex), bytes);
        Assert.Equal(id, new ObjectId(bytes));
        Assert.True(ObjectId.TryParse(ascii, out var parsed));
        Assert.Equal(id, parsed);
    }

    [Fact]
    public void Accepts_uppercase_and_writes_lowercase() =>
        Assert.Equal(Sha1, ObjectId.Parse(Sha1.ToUpperInvariant()).ToString());

    [Theory]
    [InlineData("")]
    [InlineData("0123")]
    [InlineData("0123456789abcdef0123456789abcdef0123456")]
    [InlineData("0123456789abcdef0123456789abcdef012345678")]
    [InlineData("g123456789abcdef0123456789abcdef01234567")]
    [InlineData("0123456789abcdef0123456789abcdef0123456 ")]
    [InlineData("0123456789abcdef0123456789abcdef0123456\u0660")]
    public void Refuses_anything_but_a_full_id(string text)
    {
        Assert.False(ObjectId.TryParse(text, out var id));
        Assert.Equal(default, id);
        Assert.False(ObjectId.TryParse(Encoding.UTF8.GetBytes(text), out _));
        Assert.Throws<FormatException>(() => ObjectId.Parse(text));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(19)]
    [InlineData(21)]
    [InlineData(33)]
    public void Refuses_other_lengths(int length) =>
        Assert.Throws<ArgumentException>(() => new ObjectId(new byte[length]));

    [Fact]
    public void Refuses_a_destination_that_is_too_small()
    {
        var id = ObjectId.Parse(Sha1);

        Assert.Throws<ArgumentException>(() => id.CopyTo(new byte[19]));
        Assert.Throws<ArgumentException>(() => id.CopyHexTo(new byte[39]));
    }

    [Fact]
    public void Default_value_is_the_null_sha1_id()
    {
        Assert.Equal(ObjectId.Null(GitHashAlgorithm.Sha1), default);
        Assert.True(default(ObjectId).IsNull);
        Assert.True(ObjectId.Null(GitHashAlgorithm.Sha256).IsNull);
        Assert.False(ObjectId.Parse(Sha1).IsNull);
        Assert.Equal(new string('0', 40), default(ObjectId).ToString());
    }

    [Fact]
    public void Ids_of_different_algorithms_are_never_equal()
    {
        var sha1 = ObjectId.Parse(Sha1);
        var padded = ObjectId.Parse(Sha1 + new string('0', 24));

        Assert.NotEqual(sha1, padded);
        Assert.NotEqual(0, sha1.CompareTo(padded));
        Assert.NotEqual(ObjectId.Null(GitHashAlgorithm.Sha1), ObjectId.Null(GitHashAlgorithm.Sha256));
    }

    [Fact]
    public void Every_byte_counts_in_equality_and_order()
    {
        foreach (var length in new[] { 20, 32 })
        {
            var low = new ObjectId(new byte[length]);
            for (var i = 0; i < length; i++)
            {
                var bytes = new byte[length];
                bytes[i] = 0x80;
                var high = new ObjectId(bytes);

                Assert.True(low != high);
                Assert.True(low < high);
                Assert.True(high > low);
                Assert.True(low <= high);
                Assert.False(low >= high);
            }
        }
    }

    [Fact]
    public void Sorts_like_its_bytes()
    {
        var random = new Random(5);
        var values = Enumerable.Range(0, 200).Select(_ =>
        {
            var bytes = new byte[20];
            random.NextBytes(bytes);
            return bytes;
        }).ToList();

        var expected = values.Select(Convert.ToHexStringLower).Order(StringComparer.Ordinal);

        Assert.Equal(expected, values.Select(v => new ObjectId(v)).Order().Select(id => id.ToString()));
    }

    [Fact]
    public void Chosen_ids_do_not_share_their_hash_code()
    {
        // Each pattern cancels out in a hash that folds or ignores some bytes.
        foreach (var offset in new[] { 0, 8, 12, 16 })
        {
            var codes = new HashSet<int>();
            for (var i = 0; i < 10_000; i++)
            {
                var bytes = new byte[32];
                BitConverter.TryWriteBytes(bytes.AsSpan(offset), i);
                BitConverter.TryWriteBytes(bytes.AsSpan(offset + 4), i);
                codes.Add(new ObjectId(bytes).GetHashCode());
            }

            Assert.InRange(codes.Count, 9_900, 10_000);
        }
    }
}
