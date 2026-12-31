namespace GitEngineSharp.Packs;

/// <summary>A list of instructions that rebuild an object from another one.</summary>
internal static class Delta
{
    /// <summary>The most that the two sizes at the start of a delta can take.</summary>
    public const int MaxLengthsLength = 20;

    private const int DefaultCopyLength = 0x10000;

    /// <summary>The announced size of the object that a delta gives.</summary>
    /// <param name="start">The start of the delta.</param>
    /// <exception cref="GitInvalidDataException">The delta is malformed.</exception>
    public static long ReadResultLength(ReadOnlySpan<byte> start)
    {
        ReadLength(ref start);
        return ReadLength(ref start);
    }

    /// <summary>Rebuilds an object. Nothing is allocated before the instructions are known to give the announced size.</summary>
    /// <exception cref="GitInvalidDataException">The delta is malformed, does not fit the base or gives a too large object.</exception>
    public static byte[] Apply(ReadOnlySpan<byte> source, ReadOnlySpan<byte> delta, long maxLength)
    {
        var instructions = delta;
        var sourceLength = ReadLength(ref instructions);
        var length = ReadLength(ref instructions);
        if (sourceLength != source.Length)
        {
            throw new GitInvalidDataException("A delta does not fit the size of its base.");
        }

        if (length != Measure(instructions, source.Length))
        {
            throw new GitInvalidDataException("A delta does not give an object of the announced size.");
        }

        if (length > maxLength)
        {
            throw new GitInvalidDataException($"The pack contains a delta that gives {length} bytes, more than the limit of {maxLength}.");
        }

        var result = GC.AllocateUninitializedArray<byte>((int)length);
        var destination = result.AsSpan();
        while (!instructions.IsEmpty)
        {
            var written = ReadInstruction(ref instructions, out var offset);
            var data = offset < 0 ? instructions[..written] : source.Slice((int)offset, written);
            data.CopyTo(destination);
            destination = destination[written..];
            if (offset < 0)
            {
                instructions = instructions[written..];
            }
        }

        return result;
    }

    /// <summary>Checks every instruction, and returns the size of the result.</summary>
    private static long Measure(ReadOnlySpan<byte> instructions, int sourceLength)
    {
        var total = 0L;
        while (!instructions.IsEmpty)
        {
            var length = ReadInstruction(ref instructions, out var offset);
            if (offset < 0)
            {
                if (length > instructions.Length)
                {
                    throw CreateMalformedException();
                }

                instructions = instructions[length..];
            }
            else if (offset + length > sourceLength)
            {
                throw new GitInvalidDataException("A delta copies data beyond the end of its base.");
            }

            total += length;
        }

        return total;
    }

    /// <summary>Reads an instruction, and returns the number of bytes that it adds.</summary>
    /// <param name="instructions">The instructions. What an instruction inserts is left at the start.</param>
    /// <param name="offset">Where to copy from in the base, or -1 to insert what follows.</param>
    private static int ReadInstruction(ref ReadOnlySpan<byte> instructions, out long offset)
    {
        var instruction = instructions[0];
        instructions = instructions[1..];
        if ((instruction & 0x80) == 0)
        {
            offset = -1;
            return instruction != 0 ? instruction : throw new GitInvalidDataException("A delta contains a reserved instruction.");
        }

        offset = ReadNumber(ref instructions, instruction, 4);
        var length = (int)ReadNumber(ref instructions, instruction >> 4, 3);
        return length == 0 ? DefaultCopyLength : length;
    }

    /// <summary>Reads a number of which each bit of a mask tells whether a byte is present.</summary>
    private static long ReadNumber(ref ReadOnlySpan<byte> instructions, int mask, int count)
    {
        var value = 0L;
        for (var i = 0; i < count; i++)
        {
            if ((mask & (1 << i)) != 0)
            {
                if (instructions.IsEmpty)
                {
                    throw CreateMalformedException();
                }

                value |= (long)instructions[0] << (8 * i);
                instructions = instructions[1..];
            }
        }

        return value;
    }

    private static long ReadLength(ref ReadOnlySpan<byte> delta)
    {
        var value = 0L;
        for (var shift = 0; ; shift += 7)
        {
            if (delta.IsEmpty)
            {
                throw CreateMalformedException();
            }

            var current = delta[0];
            delta = delta[1..];
            var bits = (long)(current & 0x7F);
            if (shift > 62 || bits > long.MaxValue >> shift)
            {
                throw CreateMalformedException();
            }

            value |= bits << shift;
            if ((current & 0x80) == 0)
            {
                return value;
            }
        }
    }

    private static GitInvalidDataException CreateMalformedException() => new("The pack contains a malformed delta.");
}
