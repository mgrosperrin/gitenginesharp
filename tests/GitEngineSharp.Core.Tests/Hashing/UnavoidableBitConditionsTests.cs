using System.Runtime.Intrinsics;
using GitEngineSharp.Hashing;

namespace GitEngineSharp.Core.Tests.Hashing;

public class UnavoidableBitConditionsTests
{
    [Fact]
    public void Eight_block_filter_agrees_with_the_single_block_check()
    {
        var random = new Random(4);
        var lanes = new Vector256<uint>[80];
        var w = new uint[80];
        var hits = 0;
        for (var i = 0; i < 20_000; i++)
        {
            for (var t = 0; t < lanes.Length; t++)
            {
                lanes[t] = Vector256.Create(
                    Next(random), Next(random), Next(random), Next(random), Next(random), Next(random), Next(random), Next(random));
            }

            var masks = UnavoidableBitConditions.Filter(lanes);
            for (var lane = 0; lane < 8; lane++)
            {
                for (var t = 0; t < w.Length; t++)
                {
                    w[t] = lanes[t][lane];
                }

                Assert.Equal(UnavoidableBitConditions.Check(w), UnavoidableBitConditions.Refine(w, masks[lane]));
                hits += masks[lane] != 0 ? 1 : 0;
            }
        }

        Assert.NotEqual(0, hits);
    }

    [Fact]
    public void Masks_are_those_of_the_reference_implementation()
    {
        // Digest of the masks that ubc_check.c gives for the same words, and of those given by its second half alone.
        var w = new uint[80];
        var state = 12345u;
        var digest = 1469598103934665603ul;
        var hits = 0;
        for (var i = 0; i < 100_000; i++)
        {
            for (var t = 0; t < w.Length; t++)
            {
                state ^= state << 13;
                state ^= state >> 17;
                state ^= state << 5;
                w[t] = state;
            }

            var mask = UnavoidableBitConditions.Check(w);
            digest = (digest ^ mask) * 1099511628211ul;
            digest = (digest ^ UnavoidableBitConditions.Refine(w, uint.MaxValue)) * 1099511628211ul;
            hits += mask != 0 ? 1 : 0;
        }

        Assert.Equal(4788, hits);
        Assert.Equal(0xcdac11e23013a1e5ul, digest);
    }

    [Fact]
    public void Differences_are_valid_expanded_messages()
    {
        // The expansion is linear, so the difference of two expanded blocks follows it too. This catches typing errors.
        for (var i = 0; i < DisturbanceVectors.Count; i++)
        {
            var difference = DisturbanceVectors.GetMessageDifference(i);
            for (var t = 16; t < difference.Length; t++)
            {
                var x = difference[t - 3] ^ difference[t - 8] ^ difference[t - 14] ^ difference[t - 16];
                Assert.Equal(uint.RotateLeft(x, 1), difference[t]);
            }
        }
    }

    private static uint Next(Random random) => (uint)random.NextInt64(1L << 32);
}
