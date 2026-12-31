// Ported from sha1.c of https://github.com/cr-marcstevens/sha1collisiondetection
// Copyright 2017 Marc Stevens <marc@marc-stevens.nl>, Dan Shumow <danshu@microsoft.com>
// Distributed under the MIT Software License. See THIRD-PARTY-NOTICES.txt.

using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace GitEngineSharp.Hashing;

/// <summary>SHA-1 that also reports whether the message was built with a known collision attack.</summary>
/// <remarks>
/// For each block and each disturbance vector it could come from, the other block of the collision is rebuilt.
/// If both blocks lead to the same state, the message is one half of a collision.
/// The hash is always the standard one. Reusable after each call to <see cref="Finish"/>, but not thread-safe.
/// </remarks>
internal sealed class CollisionDetectingSha1
{
    public const int HashLength = 20;
    private const int BlockLength = 64;
    private const int Steps = 80;
    private const int Lanes = 8;

    private readonly byte[] _pending = new byte[BlockLength];
    private readonly uint[] _schedule = new uint[Steps];
    private readonly Vector256<uint>[] _schedules = new Vector256<uint>[Steps];
    private State _state = State.Initial;
    private long _length;
    private bool _collisionFound;

    public void Append(ReadOnlySpan<byte> data)
    {
        var pending = (int)(_length % BlockLength);
        _length += data.Length;
        if (pending > 0)
        {
            var taken = Math.Min(BlockLength - pending, data.Length);
            data[..taken].CopyTo(_pending.AsSpan(pending));
            data = data[taken..];
            if (pending + taken < BlockLength)
            {
                return;
            }

            ProcessBlock(_pending);
        }

        while (data.Length >= Lanes * BlockLength)
        {
            ProcessLanes(data[..(Lanes * BlockLength)]);
            data = data[(Lanes * BlockLength)..];
        }

        while (data.Length >= BlockLength)
        {
            ProcessBlock(data[..BlockLength]);
            data = data[BlockLength..];
        }

        data.CopyTo(_pending);
    }

    /// <summary>Writes the hash, resets the instance and returns whether a collision attack was found.</summary>
    public bool Finish(Span<byte> hash)
    {
        var bitLength = (ulong)_length * 8;
        var pending = (int)(_length % BlockLength);
        Span<byte> padding = stackalloc byte[2 * BlockLength];
        padding.Clear();
        padding[0] = 0x80;
        var paddingLength = (pending < 56 ? 56 : 120) - pending;
        BinaryPrimitives.WriteUInt64BigEndian(padding[paddingLength..], bitLength);
        Append(padding[..(paddingLength + sizeof(ulong))]);

        _state.CopyTo(hash);
        var collisionFound = _collisionFound;
        Reset();
        return collisionFound;
    }

    public void Reset()
    {
        _state = State.Initial;
        _length = 0;
        _collisionFound = false;
    }

    private void ProcessBlock(ReadOnlySpan<byte> block)
    {
        var w = _schedule.AsSpan();
        for (var t = 0; t < 16; t++)
        {
            w[t] = BinaryPrimitives.ReadUInt32BigEndian(block[(t * sizeof(uint))..]);
        }

        for (var t = 16; t < w.Length; t++)
        {
            w[t] = BitOperations.RotateLeft(w[t - 3] ^ w[t - 8] ^ w[t - 14] ^ w[t - 16], 1);
        }

        var input = _state;
        _state = Compress(input, w, 1);
        var mask = UnavoidableBitConditions.Check(w);
        if (mask != 0)
        {
            DetectCollision(input, w, mask);
        }
    }

    /// <summary>Processes eight blocks. Only the message expansion and the bit conditions can be done side by side.</summary>
    private void ProcessLanes(ReadOnlySpan<byte> blocks)
    {
        var words = MemoryMarshal.Cast<byte, uint>(blocks);
        var w = _schedules.AsSpan();
        for (var t = 0; t < 16; t++)
        {
            var lanes = Vector256.Create(
                words[t], words[t + 16], words[t + 32], words[t + 48], words[t + 64], words[t + 80], words[t + 96], words[t + 112]);
            w[t] = BitConverter.IsLittleEndian ? ReverseEndianness(lanes) : lanes;
        }

        for (var t = 16; t < w.Length; t++)
        {
            var x = w[t - 3] ^ w[t - 8] ^ w[t - 14] ^ w[t - 16];
            w[t] = (x << 1) | (x >>> 31);
        }

        var masks = UnavoidableBitConditions.Filter(w);
        var schedules = MemoryMarshal.Cast<Vector256<uint>, uint>(w);
        for (var lane = 0; lane < Lanes; lane++)
        {
            var input = _state;
            _state = Compress(input, schedules[lane..], Lanes);
            var mask = masks[lane];
            if (mask == 0)
            {
                continue;
            }

            for (var t = 0; t < Steps; t++)
            {
                _schedule[t] = schedules[(t * Lanes) + lane];
            }

            mask = UnavoidableBitConditions.Refine(_schedule, mask);
            if (mask != 0)
            {
                DetectCollision(input, _schedule, mask);
            }
        }
    }

    private static Vector256<uint> ReverseEndianness(Vector256<uint> value) =>
        Vector256.Shuffle(
            value.AsByte(),
            Vector256.Create(
                (byte)3, 2, 1, 0, 7, 6, 5, 4, 11, 10, 9, 8, 15, 14, 13, 12,
                19, 18, 17, 16, 23, 22, 21, 20, 27, 26, 25, 24, 31, 30, 29, 28)).AsUInt32();

    private void DetectCollision(State input, ReadOnlySpan<uint> w, uint mask)
    {
        Span<uint> other = stackalloc uint[Steps];
        for (; mask != 0; mask &= mask - 1)
        {
            var index = BitOperations.TrailingZeroCount(mask);
            var difference = DisturbanceVectors.GetMessageDifference(index);
            for (var t = 0; t < other.Length; t++)
            {
                other[t] = w[t] ^ difference[t];
            }

            // Both blocks share the same working state at this step. Going back from it with the other block gives
            // the chaining value it started from, and going forward gives the one it leads to.
            var step = DisturbanceVectors.GetTestStep(index);
            var shared = Forward(input, w, 0, step);
            var otherOutput = Forward(shared, other, step, Steps).Add(Backward(shared, other, step));
            if (otherOutput == _state)
            {
                _collisionFound = true;
                return;
            }
        }
    }

    private static State Forward(State s, ReadOnlySpan<uint> w, int from, int to)
    {
        for (var t = from; t < to; t++)
        {
            var temp = BitOperations.RotateLeft(s.A, 5) + Mix(t, s.B, s.C, s.D) + s.E + w[t];
            s = new State(temp, s.A, BitOperations.RotateLeft(s.B, 30), s.C, s.D);
        }

        return s;
    }

    private static State Backward(State s, ReadOnlySpan<uint> w, int from)
    {
        for (var t = from - 1; t >= 0; t--)
        {
            var b = BitOperations.RotateRight(s.C, 30);
            var e = s.A - BitOperations.RotateLeft(s.B, 5) - Mix(t, b, s.D, s.E) - w[t];
            s = new State(s.B, b, s.D, s.E, e);
        }

        return s;
    }

    private static uint Mix(int step, uint b, uint c, uint d) => step switch
    {
        < 20 => ((b & c) | (~b & d)) + 0x5A827999,
        < 40 => (b ^ c ^ d) + 0x6ED9EBA1,
        < 60 => ((b & c) | (b & d) | (c & d)) + 0x8F1BBCDC,
        _ => (b ^ c ^ d) + 0xCA62C1D6,
    };

    /// <summary>The SHA-1 compression function.</summary>
    /// <param name="input">The chaining value.</param>
    /// <param name="w">The expanded block.</param>
    /// <param name="stride">The distance between two consecutive words of the block.</param>
    private static State Compress(State input, ReadOnlySpan<uint> w, int stride)
    {
        var (a, b, c, d, e) = input;
        var t = 0;
        for (var end = 20 * stride; t < end; t += 5 * stride)
        {
            e += BitOperations.RotateLeft(a, 5) + (d ^ (b & (c ^ d))) + 0x5A827999 + w[t];
            b = BitOperations.RotateLeft(b, 30);
            d += BitOperations.RotateLeft(e, 5) + (c ^ (a & (b ^ c))) + 0x5A827999 + w[t + stride];
            a = BitOperations.RotateLeft(a, 30);
            c += BitOperations.RotateLeft(d, 5) + (b ^ (e & (a ^ b))) + 0x5A827999 + w[t + (2 * stride)];
            e = BitOperations.RotateLeft(e, 30);
            b += BitOperations.RotateLeft(c, 5) + (a ^ (d & (e ^ a))) + 0x5A827999 + w[t + (3 * stride)];
            d = BitOperations.RotateLeft(d, 30);
            a += BitOperations.RotateLeft(b, 5) + (e ^ (c & (d ^ e))) + 0x5A827999 + w[t + (4 * stride)];
            c = BitOperations.RotateLeft(c, 30);
        }

        for (var end = 40 * stride; t < end; t += 5 * stride)
        {
            e += BitOperations.RotateLeft(a, 5) + (b ^ c ^ d) + 0x6ED9EBA1 + w[t];
            b = BitOperations.RotateLeft(b, 30);
            d += BitOperations.RotateLeft(e, 5) + (a ^ b ^ c) + 0x6ED9EBA1 + w[t + stride];
            a = BitOperations.RotateLeft(a, 30);
            c += BitOperations.RotateLeft(d, 5) + (e ^ a ^ b) + 0x6ED9EBA1 + w[t + (2 * stride)];
            e = BitOperations.RotateLeft(e, 30);
            b += BitOperations.RotateLeft(c, 5) + (d ^ e ^ a) + 0x6ED9EBA1 + w[t + (3 * stride)];
            d = BitOperations.RotateLeft(d, 30);
            a += BitOperations.RotateLeft(b, 5) + (c ^ d ^ e) + 0x6ED9EBA1 + w[t + (4 * stride)];
            c = BitOperations.RotateLeft(c, 30);
        }

        for (var end = 60 * stride; t < end; t += 5 * stride)
        {
            e += BitOperations.RotateLeft(a, 5) + ((b & c) + (d & (b ^ c))) + 0x8F1BBCDC + w[t];
            b = BitOperations.RotateLeft(b, 30);
            d += BitOperations.RotateLeft(e, 5) + ((a & b) + (c & (a ^ b))) + 0x8F1BBCDC + w[t + stride];
            a = BitOperations.RotateLeft(a, 30);
            c += BitOperations.RotateLeft(d, 5) + ((e & a) + (b & (e ^ a))) + 0x8F1BBCDC + w[t + (2 * stride)];
            e = BitOperations.RotateLeft(e, 30);
            b += BitOperations.RotateLeft(c, 5) + ((d & e) + (a & (d ^ e))) + 0x8F1BBCDC + w[t + (3 * stride)];
            d = BitOperations.RotateLeft(d, 30);
            a += BitOperations.RotateLeft(b, 5) + ((c & d) + (e & (c ^ d))) + 0x8F1BBCDC + w[t + (4 * stride)];
            c = BitOperations.RotateLeft(c, 30);
        }

        for (var end = 80 * stride; t < end; t += 5 * stride)
        {
            e += BitOperations.RotateLeft(a, 5) + (b ^ c ^ d) + 0xCA62C1D6 + w[t];
            b = BitOperations.RotateLeft(b, 30);
            d += BitOperations.RotateLeft(e, 5) + (a ^ b ^ c) + 0xCA62C1D6 + w[t + stride];
            a = BitOperations.RotateLeft(a, 30);
            c += BitOperations.RotateLeft(d, 5) + (e ^ a ^ b) + 0xCA62C1D6 + w[t + (2 * stride)];
            e = BitOperations.RotateLeft(e, 30);
            b += BitOperations.RotateLeft(c, 5) + (d ^ e ^ a) + 0xCA62C1D6 + w[t + (3 * stride)];
            d = BitOperations.RotateLeft(d, 30);
            a += BitOperations.RotateLeft(b, 5) + (c ^ d ^ e) + 0xCA62C1D6 + w[t + (4 * stride)];
            c = BitOperations.RotateLeft(c, 30);
        }

        return new State(a, b, c, d, e).Add(input);
    }

    private readonly record struct State(uint A, uint B, uint C, uint D, uint E)
    {
        public static State Initial => new(0x67452301, 0xEFCDAB89, 0x98BADCFE, 0x10325476, 0xC3D2E1F0);

        public State Add(State other) => new(A + other.A, B + other.B, C + other.C, D + other.D, E + other.E);

        public void CopyTo(Span<byte> hash)
        {
            BinaryPrimitives.WriteUInt32BigEndian(hash, A);
            BinaryPrimitives.WriteUInt32BigEndian(hash[4..], B);
            BinaryPrimitives.WriteUInt32BigEndian(hash[8..], C);
            BinaryPrimitives.WriteUInt32BigEndian(hash[12..], D);
            BinaryPrimitives.WriteUInt32BigEndian(hash[16..], E);
        }
    }
}
