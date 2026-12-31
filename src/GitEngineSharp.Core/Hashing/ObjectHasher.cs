using System.Security.Cryptography;

namespace GitEngineSharp.Hashing;

/// <summary>Computes object IDs. SHA-1 always goes through collision detection. Reusable, but not thread-safe.</summary>
internal sealed class ObjectHasher : IDisposable
{
    private readonly CollisionDetectingSha1? _sha1;
    private readonly IncrementalHash? _sha256;

    public ObjectHasher(GitHashAlgorithm algorithm)
    {
        switch (algorithm)
        {
            case GitHashAlgorithm.Sha1:
                _sha1 = new CollisionDetectingSha1();
                break;
            case GitHashAlgorithm.Sha256:
                _sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(algorithm));
        }
    }

    public void Append(ReadOnlySpan<byte> data)
    {
        if (_sha1 is not null)
        {
            _sha1.Append(data);
        }
        else
        {
            _sha256!.AppendData(data);
        }
    }

    /// <summary>Returns the ID of the data appended since the last call, and starts again.</summary>
    /// <exception cref="GitHashCollisionException">The data is part of a SHA-1 collision attack.</exception>
    public ObjectId Finish()
    {
        Span<byte> hash = stackalloc byte[ObjectId.MaxByteLength];
        if (_sha1 is not null)
        {
            return _sha1.Finish(hash)
                ? throw new GitHashCollisionException()
                : new ObjectId(hash[..CollisionDetectingSha1.HashLength]);
        }

        return new ObjectId(hash[.._sha256!.GetHashAndReset(hash)]);
    }

    /// <summary>Forgets the data appended since the last call to <see cref="Finish"/>, for example after a read error.</summary>
    public void Reset()
    {
        _sha1?.Reset();
        if (_sha256 is not null)
        {
            Span<byte> ignored = stackalloc byte[ObjectId.MaxByteLength];
            _sha256.GetHashAndReset(ignored);
        }
    }

    public void Dispose() => _sha256?.Dispose();
}
