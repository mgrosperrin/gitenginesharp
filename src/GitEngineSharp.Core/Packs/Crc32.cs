namespace GitEngineSharp.Packs;

/// <summary>The CRC-32 of zlib and PNG, which pack indexes contain. .NET only provides it in a separate package.</summary>
internal static class Crc32
{
    private const uint Polynomial = 0xEDB88320;

    // Table n gives the effect of a byte that is followed by n others.
    private static readonly uint[][] Tables = CreateTables();

    /// <summary>Continues a CRC with more data. The CRC of nothing is 0.</summary>
    public static uint Append(uint crc, ReadOnlySpan<byte> data)
    {
        crc = ~crc;
        var (t0, t1, t2, t3) = (Tables[0], Tables[1], Tables[2], Tables[3]);
        while (data.Length >= 4)
        {
            crc ^= System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data);
            crc = t3[(byte)crc] ^ t2[(byte)(crc >> 8)] ^ t1[(byte)(crc >> 16)] ^ t0[crc >> 24];
            data = data[4..];
        }

        foreach (var value in data)
        {
            crc = (crc >> 8) ^ t0[(byte)(crc ^ value)];
        }

        return ~crc;
    }

    private static uint[][] CreateTables()
    {
        uint[][] tables = [new uint[256], new uint[256], new uint[256], new uint[256]];
        for (var i = 0u; i < 256; i++)
        {
            var value = i;
            for (var bit = 0; bit < 8; bit++)
            {
                value = (value & 1) != 0 ? (value >> 1) ^ Polynomial : value >> 1;
            }

            tables[0][i] = value;
        }

        for (var i = 0; i < 256; i++)
        {
            for (var n = 1; n < tables.Length; n++)
            {
                var previous = tables[n - 1][i];
                tables[n][i] = (previous >> 8) ^ tables[0][(byte)previous];
            }
        }

        return tables;
    }
}
