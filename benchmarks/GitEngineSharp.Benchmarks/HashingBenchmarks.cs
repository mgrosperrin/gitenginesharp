using System.Security.Cryptography;
using BenchmarkDotNet.Attributes;
using GitEngineSharp.Hashing;

namespace GitEngineSharp.Benchmarks;

/// <summary>Cost of collision detection, compared with the platform's SHA-1.</summary>
public class HashingBenchmarks : IDisposable
{
    private readonly ObjectHasher _hasher = new(GitHashAlgorithm.Sha1);
    private byte[] _data = [];

    [Params(200, 10_000, 10_000_000)]
    public int Size { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _data = new byte[Size];
        new Random(1).NextBytes(_data);
    }

#pragma warning disable CA5350 // Reference to compare with.
    [Benchmark(Baseline = true)]
    public byte[] Platform() => SHA1.HashData(_data);
#pragma warning restore CA5350

    [Benchmark]
    public ObjectId CollisionDetecting()
    {
        _hasher.Append(_data);
        return _hasher.Finish();
    }

    public void Dispose()
    {
        _hasher.Dispose();
        GC.SuppressFinalize(this);
    }
}
