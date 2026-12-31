using System.Security.Cryptography;

namespace GitEngineSharp.Hashing;

/// <summary>
/// The platform's hash functions, faster but without collision detection. Only for checksums and for comparing a
/// content with an ID already computed by <see cref="ObjectHasher"/>, never to identify an object.
/// </summary>
internal static class FastHash
{
    public static IncrementalHash Create(GitHashAlgorithm algorithm) => IncrementalHash.CreateHash(algorithm switch
    {
#pragma warning disable CA5350 // Git's formats require SHA-1.
        GitHashAlgorithm.Sha1 => HashAlgorithmName.SHA1,
#pragma warning restore CA5350
        GitHashAlgorithm.Sha256 => HashAlgorithmName.SHA256,
        _ => throw new ArgumentOutOfRangeException(nameof(algorithm)),
    });

    public static ObjectId Finish(IncrementalHash hash)
    {
        Span<byte> bytes = stackalloc byte[ObjectId.MaxByteLength];
        return new ObjectId(bytes[..hash.GetHashAndReset(bytes)]);
    }
}
