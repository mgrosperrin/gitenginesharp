// Converted from ubc_check.c of https://github.com/cr-marcstevens/sha1collisiondetection
// Copyright 2017 Marc Stevens <marc@marc-stevens.nl>, Dan Shumow <danshu@microsoft.com>
// Distributed under the MIT Software License. See THIRD-PARTY-NOTICES.txt.

using System.Runtime.Intrinsics;

namespace GitEngineSharp.Hashing;

/// <summary>
/// Unavoidable bit conditions: quickly tells which disturbance vectors a message block could have been built from.
/// Each bit of a mask stands for one disturbance vector, in the order of <see cref="DisturbanceVectors"/>.
/// </summary>
/// <remarks>
/// An attack block always satisfies every condition of its vector, so a cleared bit proves the vector was not used.
/// A set bit proves nothing: it only requires the full check.
/// </remarks>
internal static class UnavoidableBitConditions
{
    /// <summary>Evaluates the conditions shared by several vectors, on eight blocks at once.</summary>
    /// <param name="w">The 80 words of the expanded blocks, one block per vector lane.</param>
    public static Vector256<uint> Filter(ReadOnlySpan<Vector256<uint>> w)
    {
        w = w[..80];
        var mask = Vector256<uint>.AllBitsSet;
        mask &= ((((w[44] ^ w[45]) >>> 29) & Vector256<uint>.One) - Vector256<uint>.One) | Vector256.Create(~0x0283A080u);
        mask &= ((((w[49] ^ w[50]) >>> 29) & Vector256<uint>.One) - Vector256<uint>.One) | Vector256.Create(~0xC2810008u);
        mask &= ((((w[48] ^ w[49]) >>> 29) & Vector256<uint>.One) - Vector256<uint>.One) | Vector256.Create(~0x60A08004u);
        mask &= (((w[47] ^ (w[50] >>> 25)) & Vector256.Create(0x10u)) - Vector256.Create(0x10u)) | Vector256.Create(~0x82012220u);
        mask &= ((((w[47] ^ w[48]) >>> 29) & Vector256<uint>.One) - Vector256<uint>.One) | Vector256.Create(~0x30302002u);
        mask &= ((((w[46] >>> 4) ^ (w[49] >>> 29)) & Vector256<uint>.One) - Vector256<uint>.One) | Vector256.Create(~0x40808888u);
        mask &= ((((w[46] ^ w[47]) >>> 29) & Vector256<uint>.One) - Vector256<uint>.One) | Vector256.Create(~0x18180801u);
        mask &= ((((w[45] >>> 4) ^ (w[48] >>> 29)) & Vector256<uint>.One) - Vector256<uint>.One) | Vector256.Create(~0x20202224u);
        mask &= ((((w[45] ^ w[46]) >>> 29) & Vector256<uint>.One) - Vector256<uint>.One) | Vector256.Create(~0x0A0A8200u);
        mask &= ((((w[44] >>> 4) ^ (w[47] >>> 29)) & Vector256<uint>.One) - Vector256<uint>.One) | Vector256.Create(~0x1010088Au);
        mask &= ((((w[43] >>> 4) ^ (w[46] >>> 29)) & Vector256<uint>.One) - Vector256<uint>.One) | Vector256.Create(~0x08080225u);
        mask &= ((((w[43] ^ w[44]) >>> 29) & Vector256<uint>.One) - Vector256<uint>.One) | Vector256.Create(~0x00A12820u);
        mask &= ((((w[42] >>> 4) ^ (w[45] >>> 29)) & Vector256<uint>.One) - Vector256<uint>.One) | Vector256.Create(~0x0202808Au);
        mask &= ((((w[41] >>> 4) ^ (w[44] >>> 29)) & Vector256<uint>.One) - Vector256<uint>.One) | Vector256.Create(~0x00812025u);
        mask &= ((((w[40] ^ w[41]) >>> 29) & Vector256<uint>.One) - Vector256<uint>.One) | Vector256.Create(~0x800A00A2u);
        mask &= ((((w[54] ^ w[55]) >>> 29) & Vector256<uint>.One) - Vector256<uint>.One) | Vector256.Create(~0xC0882000u);
        mask &= ((((w[53] ^ w[54]) >>> 29) & Vector256<uint>.One) - Vector256<uint>.One) | Vector256.Create(~0x60220800u);
        mask &= ((((w[52] ^ w[53]) >>> 29) & Vector256<uint>.One) - Vector256<uint>.One) | Vector256.Create(~0x30110200u);
        mask &= (((w[50] ^ (w[53] >>> 25)) & Vector256.Create(0x10u)) - Vector256.Create(0x10u)) | Vector256.Create(~0x20128800u);
        mask &= ((((w[50] ^ w[51]) >>> 29) & Vector256<uint>.One) - Vector256<uint>.One) | Vector256.Create(~0x8A020020u);
        mask &= (((w[49] ^ (w[52] >>> 25)) & Vector256.Create(0x10u)) - Vector256.Create(0x10u)) | Vector256.Create(~0x10092200u);
        mask &= (((w[48] ^ (w[51] >>> 25)) & Vector256.Create(0x10u)) - Vector256.Create(0x10u)) | Vector256.Create(~0x08028880u);
        mask &= ((((w[42] ^ w[43]) >>> 29) & Vector256<uint>.One) - Vector256<uint>.One) | Vector256.Create(~0x00300A08u);
        mask &= ((((w[41] ^ w[42]) >>> 29) & Vector256<uint>.One) - Vector256<uint>.One) | Vector256.Create(~0x00180284u);
        mask &= ((((w[40] >>> 4) ^ (w[43] >>> 29)) & Vector256<uint>.One) - Vector256<uint>.One) | Vector256.Create(~0x8020080Au);
        mask &= ((((w[39] >>> 4) ^ (w[42] >>> 29)) & Vector256<uint>.One) - Vector256<uint>.One) | Vector256.Create(~0x40100205u);
        mask &= ((((w[38] >>> 4) ^ (w[41] >>> 29)) & Vector256<uint>.One) - Vector256<uint>.One) | Vector256.Create(~0xA0080082u);
        mask &= ((((w[37] >>> 4) ^ (w[40] >>> 29)) & Vector256<uint>.One) - Vector256<uint>.One) | Vector256.Create(~0x50020021u);
        mask &= ((((w[55] ^ w[56]) >>> 29) & Vector256<uint>.One) - Vector256<uint>.One) | Vector256.Create(~0x82108000u);
        mask &= (((w[52] ^ (w[55] >>> 25)) & Vector256.Create(0x10u)) - Vector256.Create(0x10u)) | Vector256.Create(~0x80908000u);
        mask &= (((w[51] ^ (w[54] >>> 25)) & Vector256.Create(0x10u)) - Vector256.Create(0x10u)) | Vector256.Create(~0x40282000u);
        mask &= ((((w[51] ^ w[52]) >>> 29) & Vector256<uint>.One) - Vector256<uint>.One) | Vector256.Create(~0x18080080u);
        mask &= ((((w[36] >>> 4) ^ (w[40] >>> 29)) & Vector256<uint>.One) - Vector256<uint>.One) | Vector256.Create(~0x00110208u);
        mask &= (Vector256<uint>.Zero - (((w[53] ^ w[56]) >>> 29) & Vector256<uint>.One)) | Vector256.Create(~0x00308000u);
        mask &= (Vector256<uint>.Zero - (((w[51] ^ w[54]) >>> 29) & Vector256<uint>.One)) | Vector256.Create(~0x000A0800u);
        mask &= (Vector256<uint>.Zero - (((w[50] ^ w[52]) >>> 29) & Vector256<uint>.One)) | Vector256.Create(~0x00012200u);
        mask &= (Vector256<uint>.Zero - (((w[49] ^ w[51]) >>> 29) & Vector256<uint>.One)) | Vector256.Create(~0x00008880u);
        mask &= (Vector256<uint>.Zero - (((w[48] ^ w[50]) >>> 29) & Vector256<uint>.One)) | Vector256.Create(~0x00002220u);
        mask &= (Vector256<uint>.Zero - (((w[47] ^ w[49]) >>> 29) & Vector256<uint>.One)) | Vector256.Create(~0x00000888u);
        mask &= (Vector256<uint>.Zero - (((w[46] ^ w[48]) >>> 29) & Vector256<uint>.One)) | Vector256.Create(~0x00000224u);
        mask &= (((w[45] ^ w[47]) & Vector256.Create(0x40u)) - Vector256.Create(0x40u)) | Vector256.Create(~0x00004440u);
        mask &= (Vector256<uint>.Zero - (((w[45] ^ w[47]) >>> 29) & Vector256<uint>.One)) | Vector256.Create(~0x0000008Au);
        mask &= ((((w[44] ^ w[46]) >>> 6) & Vector256<uint>.One) - Vector256<uint>.One) | Vector256.Create(~0x00001110u);
        mask &= (Vector256<uint>.Zero - (((w[44] ^ w[46]) >>> 29) & Vector256<uint>.One)) | Vector256.Create(~0x00000025u);
        mask &= (Vector256<uint>.Zero - ((w[41] ^ (w[42] >>> 5)) & Vector256.Create(0x2u))) | Vector256.Create(~0x04040100u);
        mask &= (Vector256<uint>.Zero - ((w[40] ^ (w[41] >>> 5)) & Vector256.Create(0x2u))) | Vector256.Create(~0x01004040u);
        mask &= (Vector256<uint>.Zero - (((w[40] ^ w[42]) >>> 4) & Vector256<uint>.One)) | Vector256.Create(~0x8000000Au);
        mask &= (Vector256<uint>.Zero - ((w[39] ^ (w[40] >>> 5)) & Vector256.Create(0x2u))) | Vector256.Create(~0x00401010u);
        mask &= (Vector256<uint>.Zero - (((w[39] ^ w[41]) >>> 4) & Vector256<uint>.One)) | Vector256.Create(~0x40000005u);
        mask &= (Vector256<uint>.Zero - (((w[38] ^ w[40]) >>> 4) & Vector256<uint>.One)) | Vector256.Create(~0xA0000002u);
        mask &= (Vector256<uint>.Zero - (((w[37] ^ w[39]) >>> 4) & Vector256<uint>.One)) | Vector256.Create(~0x50000001u);
        mask &= (Vector256<uint>.Zero - ((w[36] ^ (w[37] >>> 5)) & Vector256.Create(0x2u))) | Vector256.Create(~0x00041040u);
        mask &= ((((w[35] >>> 4) ^ (w[39] >>> 29)) & Vector256<uint>.One) - Vector256<uint>.One) | Vector256.Create(~0x00080084u);
        mask &= (Vector256<uint>.Zero - ((w[63] ^ (w[64] >>> 5)) & Vector256.Create(0x1u))) | Vector256.Create(~0x00100080u);
        mask &= (Vector256<uint>.Zero - ((w[63] ^ (w[64] >>> 5)) & Vector256.Create(0x2u))) | Vector256.Create(~0x00010004u);
        mask &= (Vector256<uint>.Zero - ((w[62] ^ (w[63] >>> 5)) & Vector256.Create(0x1u))) | Vector256.Create(~0x00080020u);
        mask &= (Vector256<uint>.Zero - ((w[61] ^ (w[62] >>> 5)) & Vector256.Create(0x1u))) | Vector256.Create(~0x00020008u);
        mask &= (Vector256<uint>.Zero - ((w[61] ^ (w[62] >>> 5)) & Vector256.Create(0x4u))) | Vector256.Create(~0x00040010u);
        mask &= (Vector256<uint>.Zero - ((w[60] ^ (w[61] >>> 5)) & Vector256.Create(0x1u))) | Vector256.Create(~0x00010004u);
        mask &= ((((w[58] ^ w[59]) >>> 29) & Vector256<uint>.One) - Vector256<uint>.One) | Vector256.Create(~0x22000000u);
        mask &= ((((w[57] ^ w[58]) >>> 29) & Vector256<uint>.One) - Vector256<uint>.One) | Vector256.Create(~0x10800000u);
        mask &= (((w[56] ^ (w[59] >>> 25)) & Vector256.Create(0x10u)) - Vector256.Create(0x10u)) | Vector256.Create(~0x28000000u);
        mask &= (Vector256<uint>.Zero - (((w[56] ^ w[59]) >>> 29) & Vector256<uint>.One)) | Vector256.Create(~0x0A000000u);
        mask &= ((((w[56] ^ w[57]) >>> 29) & Vector256<uint>.One) - Vector256<uint>.One) | Vector256.Create(~0x08200000u);
        mask &= (((w[55] ^ (w[58] >>> 25)) & Vector256.Create(0x10u)) - Vector256.Create(0x10u)) | Vector256.Create(~0x12000000u);
        mask &= (((w[54] ^ (w[57] >>> 25)) & Vector256.Create(0x10u)) - Vector256.Create(0x10u)) | Vector256.Create(~0x08800000u);
        mask &= (((w[53] ^ (w[56] >>> 25)) & Vector256.Create(0x10u)) - Vector256.Create(0x10u)) | Vector256.Create(~0x02200000u);
        mask &= (((w[51] ^ (w[50] >>> 5)) & Vector256.Create(0x2u)) - Vector256.Create(0x2u)) | Vector256.Create(~0x00041000u);
        mask &= (((w[48] ^ w[50]) & Vector256.Create(0x40u)) - Vector256.Create(0x40u)) | Vector256.Create(~0x00041000u);
        mask &= (Vector256<uint>.Zero - (((w[48] ^ w[55]) >>> 29) & Vector256<uint>.One)) | Vector256.Create(~0x0000A000u);
        mask &= (((w[47] ^ w[49]) & Vector256.Create(0x40u)) - Vector256.Create(0x40u)) | Vector256.Create(~0x00004400u);
        mask &= (((w[48] ^ (w[47] >>> 5)) & Vector256.Create(0x2u)) - Vector256.Create(0x2u)) | Vector256.Create(~0x04000040u);
        mask &= (((w[46] ^ w[48]) & Vector256.Create(0x40u)) - Vector256.Create(0x40u)) | Vector256.Create(~0x00001100u);
        mask &= (((w[47] ^ (w[46] >>> 5)) & Vector256.Create(0x2u)) - Vector256.Create(0x2u)) | Vector256.Create(~0x01000010u);
        mask &= (Vector256<uint>.Zero - ((w[44] ^ (w[45] >>> 5)) & Vector256.Create(0x2u))) | Vector256.Create(~0x00404000u);
        mask &= (((w[43] ^ w[45]) & Vector256.Create(0x40u)) - Vector256.Create(0x40u)) | Vector256.Create(~0x00000440u);
        mask &= ((((w[42] ^ w[44]) >>> 6) & Vector256<uint>.One) - Vector256<uint>.One) | Vector256.Create(~0x00000110u);
        mask &= (((w[43] ^ (w[42] >>> 5)) & Vector256.Create(0x2u)) - Vector256.Create(0x2u)) | Vector256.Create(~0x04040000u);
        mask &= (((w[42] ^ (w[41] >>> 5)) & Vector256.Create(0x2u)) - Vector256.Create(0x2u)) | Vector256.Create(~0x01004000u);
        mask &= (((w[41] ^ (w[40] >>> 5)) & Vector256.Create(0x2u)) - Vector256.Create(0x2u)) | Vector256.Create(~0x00401000u);
        mask &= (((w[39] ^ (w[43] >>> 25)) & Vector256.Create(0x10u)) - Vector256.Create(0x10u)) | Vector256.Create(~0x02008000u);
        mask &= (((w[38] ^ (w[42] >>> 25)) & Vector256.Create(0x10u)) - Vector256.Create(0x10u)) | Vector256.Create(~0x00802000u);
        mask &= (Vector256<uint>.Zero - ((w[37] ^ (w[38] >>> 5)) & Vector256.Create(0x2u))) | Vector256.Create(~0x00004100u);
        mask &= (((w[37] ^ (w[41] >>> 25)) & Vector256.Create(0x10u)) - Vector256.Create(0x10u)) | Vector256.Create(~0x00200800u);
        mask &= (Vector256<uint>.Zero - ((w[36] ^ w[38]) & Vector256.Create(0x10u))) | Vector256.Create(~0x28000000u);
        mask &= (Vector256<uint>.Zero - ((w[35] ^ (w[36] >>> 5)) & Vector256.Create(0x2u))) | Vector256.Create(~0x00000410u);
        mask &= (((w[35] ^ (w[39] >>> 25)) & Vector256.Create(0x8u)) - Vector256.Create(0x8u)) | Vector256.Create(~0x00082000u);
        return mask;
    }

    /// <summary>Evaluates all the conditions on one block.</summary>
    /// <param name="w">The 80 words of the expanded block.</param>
    public static uint Check(ReadOnlySpan<uint> w)
    {
        w = w[..80];
        var mask = uint.MaxValue;
        mask &= ((((w[44] ^ w[45]) >> 29) & 1) - 1) | ~0x0283A080u;
        mask &= ((((w[49] ^ w[50]) >> 29) & 1) - 1) | ~0xC2810008u;
        mask &= ((((w[48] ^ w[49]) >> 29) & 1) - 1) | ~0x60A08004u;
        mask &= (((w[47] ^ (w[50] >> 25)) & (1u << 4)) - (1u << 4)) | ~0x82012220u;
        mask &= ((((w[47] ^ w[48]) >> 29) & 1) - 1) | ~0x30302002u;
        mask &= ((((w[46] >> 4) ^ (w[49] >> 29)) & 1) - 1) | ~0x40808888u;
        mask &= ((((w[46] ^ w[47]) >> 29) & 1) - 1) | ~0x18180801u;
        mask &= ((((w[45] >> 4) ^ (w[48] >> 29)) & 1) - 1) | ~0x20202224u;
        mask &= ((((w[45] ^ w[46]) >> 29) & 1) - 1) | ~0x0A0A8200u;
        mask &= ((((w[44] >> 4) ^ (w[47] >> 29)) & 1) - 1) | ~0x1010088Au;
        mask &= ((((w[43] >> 4) ^ (w[46] >> 29)) & 1) - 1) | ~0x08080225u;
        mask &= ((((w[43] ^ w[44]) >> 29) & 1) - 1) | ~0x00A12820u;
        mask &= ((((w[42] >> 4) ^ (w[45] >> 29)) & 1) - 1) | ~0x0202808Au;
        mask &= ((((w[41] >> 4) ^ (w[44] >> 29)) & 1) - 1) | ~0x00812025u;
        mask &= ((((w[40] ^ w[41]) >> 29) & 1) - 1) | ~0x800A00A2u;
        mask &= ((((w[54] ^ w[55]) >> 29) & 1) - 1) | ~0xC0882000u;
        mask &= ((((w[53] ^ w[54]) >> 29) & 1) - 1) | ~0x60220800u;
        mask &= ((((w[52] ^ w[53]) >> 29) & 1) - 1) | ~0x30110200u;
        mask &= (((w[50] ^ (w[53] >> 25)) & (1u << 4)) - (1u << 4)) | ~0x20128800u;
        mask &= ((((w[50] ^ w[51]) >> 29) & 1) - 1) | ~0x8A020020u;
        mask &= (((w[49] ^ (w[52] >> 25)) & (1u << 4)) - (1u << 4)) | ~0x10092200u;
        mask &= (((w[48] ^ (w[51] >> 25)) & (1u << 4)) - (1u << 4)) | ~0x08028880u;
        mask &= ((((w[42] ^ w[43]) >> 29) & 1) - 1) | ~0x00300A08u;
        mask &= ((((w[41] ^ w[42]) >> 29) & 1) - 1) | ~0x00180284u;
        mask &= ((((w[40] >> 4) ^ (w[43] >> 29)) & 1) - 1) | ~0x8020080Au;
        mask &= ((((w[39] >> 4) ^ (w[42] >> 29)) & 1) - 1) | ~0x40100205u;
        mask &= ((((w[38] >> 4) ^ (w[41] >> 29)) & 1) - 1) | ~0xA0080082u;
        mask &= ((((w[37] >> 4) ^ (w[40] >> 29)) & 1) - 1) | ~0x50020021u;
        mask &= ((((w[55] ^ w[56]) >> 29) & 1) - 1) | ~0x82108000u;
        mask &= (((w[52] ^ (w[55] >> 25)) & (1u << 4)) - (1u << 4)) | ~0x80908000u;
        mask &= (((w[51] ^ (w[54] >> 25)) & (1u << 4)) - (1u << 4)) | ~0x40282000u;
        mask &= ((((w[51] ^ w[52]) >> 29) & 1) - 1) | ~0x18080080u;
        mask &= ((((w[36] >> 4) ^ (w[40] >> 29)) & 1) - 1) | ~0x00110208u;
        mask &= (0u - (((w[53] ^ w[56]) >> 29) & 1)) | ~0x00308000u;
        mask &= (0u - (((w[51] ^ w[54]) >> 29) & 1)) | ~0x000A0800u;
        mask &= (0u - (((w[50] ^ w[52]) >> 29) & 1)) | ~0x00012200u;
        mask &= (0u - (((w[49] ^ w[51]) >> 29) & 1)) | ~0x00008880u;
        mask &= (0u - (((w[48] ^ w[50]) >> 29) & 1)) | ~0x00002220u;
        mask &= (0u - (((w[47] ^ w[49]) >> 29) & 1)) | ~0x00000888u;
        mask &= (0u - (((w[46] ^ w[48]) >> 29) & 1)) | ~0x00000224u;
        mask &= (((w[45] ^ w[47]) & (1u << 6)) - (1u << 6)) | ~0x00004440u;
        mask &= (0u - (((w[45] ^ w[47]) >> 29) & 1)) | ~0x0000008Au;
        mask &= ((((w[44] ^ w[46]) >> 6) & 1) - 1) | ~0x00001110u;
        mask &= (0u - (((w[44] ^ w[46]) >> 29) & 1)) | ~0x00000025u;
        mask &= (0u - ((w[41] ^ (w[42] >> 5)) & (1u << 1))) | ~0x04040100u;
        mask &= (0u - ((w[40] ^ (w[41] >> 5)) & (1u << 1))) | ~0x01004040u;
        mask &= (0u - (((w[40] ^ w[42]) >> 4) & 1)) | ~0x8000000Au;
        mask &= (0u - ((w[39] ^ (w[40] >> 5)) & (1u << 1))) | ~0x00401010u;
        mask &= (0u - (((w[39] ^ w[41]) >> 4) & 1)) | ~0x40000005u;
        mask &= (0u - (((w[38] ^ w[40]) >> 4) & 1)) | ~0xA0000002u;
        mask &= (0u - (((w[37] ^ w[39]) >> 4) & 1)) | ~0x50000001u;
        mask &= (0u - ((w[36] ^ (w[37] >> 5)) & (1u << 1))) | ~0x00041040u;
        mask &= ((((w[35] >> 4) ^ (w[39] >> 29)) & 1) - 1) | ~0x00080084u;
        mask &= (0u - ((w[63] ^ (w[64] >> 5)) & (1u << 0))) | ~0x00100080u;
        mask &= (0u - ((w[63] ^ (w[64] >> 5)) & (1u << 1))) | ~0x00010004u;
        mask &= (0u - ((w[62] ^ (w[63] >> 5)) & (1u << 0))) | ~0x00080020u;
        mask &= (0u - ((w[61] ^ (w[62] >> 5)) & (1u << 0))) | ~0x00020008u;
        mask &= (0u - ((w[61] ^ (w[62] >> 5)) & (1u << 2))) | ~0x00040010u;
        mask &= (0u - ((w[60] ^ (w[61] >> 5)) & (1u << 0))) | ~0x00010004u;
        mask &= ((((w[58] ^ w[59]) >> 29) & 1) - 1) | ~0x22000000u;
        mask &= ((((w[57] ^ w[58]) >> 29) & 1) - 1) | ~0x10800000u;
        mask &= (((w[56] ^ (w[59] >> 25)) & (1u << 4)) - (1u << 4)) | ~0x28000000u;
        mask &= (0u - (((w[56] ^ w[59]) >> 29) & 1)) | ~0x0A000000u;
        mask &= ((((w[56] ^ w[57]) >> 29) & 1) - 1) | ~0x08200000u;
        mask &= (((w[55] ^ (w[58] >> 25)) & (1u << 4)) - (1u << 4)) | ~0x12000000u;
        mask &= (((w[54] ^ (w[57] >> 25)) & (1u << 4)) - (1u << 4)) | ~0x08800000u;
        mask &= (((w[53] ^ (w[56] >> 25)) & (1u << 4)) - (1u << 4)) | ~0x02200000u;
        mask &= (((w[51] ^ (w[50] >> 5)) & (1u << 1)) - (1u << 1)) | ~0x00041000u;
        mask &= (((w[48] ^ w[50]) & (1u << 6)) - (1u << 6)) | ~0x00041000u;
        mask &= (0u - (((w[48] ^ w[55]) >> 29) & 1)) | ~0x0000A000u;
        mask &= (((w[47] ^ w[49]) & (1u << 6)) - (1u << 6)) | ~0x00004400u;
        mask &= (((w[48] ^ (w[47] >> 5)) & (1u << 1)) - (1u << 1)) | ~0x04000040u;
        mask &= (((w[46] ^ w[48]) & (1u << 6)) - (1u << 6)) | ~0x00001100u;
        mask &= (((w[47] ^ (w[46] >> 5)) & (1u << 1)) - (1u << 1)) | ~0x01000010u;
        mask &= (0u - ((w[44] ^ (w[45] >> 5)) & (1u << 1))) | ~0x00404000u;
        mask &= (((w[43] ^ w[45]) & (1u << 6)) - (1u << 6)) | ~0x00000440u;
        mask &= ((((w[42] ^ w[44]) >> 6) & 1) - 1) | ~0x00000110u;
        mask &= (((w[43] ^ (w[42] >> 5)) & (1u << 1)) - (1u << 1)) | ~0x04040000u;
        mask &= (((w[42] ^ (w[41] >> 5)) & (1u << 1)) - (1u << 1)) | ~0x01004000u;
        mask &= (((w[41] ^ (w[40] >> 5)) & (1u << 1)) - (1u << 1)) | ~0x00401000u;
        mask &= (((w[39] ^ (w[43] >> 25)) & (1u << 4)) - (1u << 4)) | ~0x02008000u;
        mask &= (((w[38] ^ (w[42] >> 25)) & (1u << 4)) - (1u << 4)) | ~0x00802000u;
        mask &= (0u - ((w[37] ^ (w[38] >> 5)) & (1u << 1))) | ~0x00004100u;
        mask &= (((w[37] ^ (w[41] >> 25)) & (1u << 4)) - (1u << 4)) | ~0x00200800u;
        mask &= (0u - ((w[36] ^ w[38]) & (1u << 4))) | ~0x28000000u;
        mask &= (0u - ((w[35] ^ (w[36] >> 5)) & (1u << 1))) | ~0x00000410u;
        mask &= (((w[35] ^ (w[39] >> 25)) & (1u << 3)) - (1u << 3)) | ~0x00082000u;
        return mask == 0 ? 0 : Refine(w, mask);
    }

    /// <summary>Clears from <paramref name="mask"/> the vectors excluded by the conditions specific to each one.</summary>
    public static uint Refine(ReadOnlySpan<uint> w, uint mask)
    {
        w = w[..80];
        if ((mask & 0x00000001u) != 0
            && (((w[61] ^ (w[62] >> 5)) & 0x2u) == 0
                || ((w[59] ^ (w[63] >> 25)) & 0x20u) != 0
                || ((w[58] ^ (w[63] >> 30)) & 0x1u) == 0))
        {
            mask &= ~0x00000001u;
        }

        if ((mask & 0x00000002u) != 0
            && (((w[62] ^ (w[63] >> 5)) & 0x2u) == 0
                || ((w[60] ^ (w[64] >> 25)) & 0x20u) != 0
                || ((w[59] ^ (w[64] >> 30)) & 0x1u) == 0))
        {
            mask &= ~0x00000002u;
        }

        if ((mask & 0x00000040u) != 0
            && (((w[62] ^ (w[63] >> 5)) & 0x4u) == 0
                || ((w[41] ^ w[43]) & 0x40u) != 0))
        {
            mask &= ~0x00000040u;
        }

        if ((mask & 0x00000100u) != 0
            && (((w[63] ^ (w[64] >> 5)) & 0x4u) == 0
                || ((w[48] ^ (w[49] << 5)) & 0x40u) != 0))
        {
            mask &= ~0x00000100u;
        }

        if ((mask & 0x00000400u) != 0
            && (((w[49] ^ (w[50] << 5)) & 0x40u) != 0
                || ((w[42] ^ w[50]) & 0x2u) == 0
                || ((w[39] ^ (w[40] << 5)) & 0x40u) != 0
                || ((w[38] ^ w[40]) & 0x2u) == 0))
        {
            mask &= ~0x00000400u;
        }

        if ((mask & 0x00004000u) != 0
            && (((w[51] ^ (w[52] << 5)) & 0x40u) != 0
                || ((w[49] ^ w[51]) & 0x40u) != 0
                || ((w[37] ^ (w[37] >> 5)) & 0x2u) != 0
                || ((w[35] ^ (w[39] >> 25)) & 0x20u) != 0))
        {
            mask &= ~0x00004000u;
        }

        if ((mask & 0x00100000u) != 0
            && (((w[36] ^ (w[40] >> 25)) & 0x8u) != 0
                || ((w[35] ^ (w[40] << 2)) & 0x40000000u) == 0))
        {
            mask &= ~0x00100000u;
        }

        if ((mask & 0x00200000u) != 0
            && (((w[37] ^ (w[41] >> 25)) & 0x8u) != 0
                || ((w[36] ^ (w[41] << 2)) & 0x40000000u) == 0))
        {
            mask &= ~0x00200000u;
        }

        if ((mask & 0x00400000u) != 0
            && (((w[53] ^ (w[54] << 5)) & 0x40u) != 0
                || ((w[51] ^ w[53]) & 0x40u) != 0
                || ((w[50] ^ w[54]) & 0x2u) == 0
                || ((w[45] ^ (w[46] << 5)) & 0x40u) != 0
                || ((w[37] ^ (w[41] >> 25)) & 0x20u) != 0
                || ((w[36] ^ (w[41] >> 30)) & 0x1u) == 0))
        {
            mask &= ~0x00400000u;
        }

        if ((mask & 0x00800000u) != 0
            && (((w[55] ^ w[58]) & 0x20000000u) == 0
                || ((w[38] ^ (w[42] >> 25)) & 0x8u) != 0
                || ((w[37] ^ (w[42] << 2)) & 0x40000000u) == 0))
        {
            mask &= ~0x00800000u;
        }

        if ((mask & 0x01000000u) != 0
            && (((w[54] ^ (w[55] << 5)) & 0x40u) != 0
                || ((w[52] ^ w[54]) & 0x40u) != 0
                || ((w[51] ^ w[55]) & 0x2u) == 0
                || ((w[45] ^ w[47]) & 0x2u) == 0
                || ((w[38] ^ (w[42] >> 25)) & 0x20u) != 0
                || ((w[37] ^ (w[42] >> 30)) & 0x1u) == 0))
        {
            mask &= ~0x01000000u;
        }

        if ((mask & 0x02000000u) != 0
            && (((w[39] ^ (w[43] >> 25)) & 0x8u) != 0
                || ((w[38] ^ (w[43] << 2)) & 0x40000000u) == 0))
        {
            mask &= ~0x02000000u;
        }

        if ((mask & 0x04000000u) != 0
            && (((w[55] ^ (w[56] << 5)) & 0x40u) != 0
                || ((w[53] ^ w[55]) & 0x40u) != 0
                || ((w[52] ^ w[56]) & 0x2u) == 0
                || ((w[46] ^ w[48]) & 0x2u) == 0
                || ((w[39] ^ (w[43] >> 25)) & 0x20u) != 0
                || ((w[38] ^ (w[43] >> 30)) & 0x1u) == 0))
        {
            mask &= ~0x04000000u;
        }

        if ((mask & 0x08000000u) != 0
            && (((w[59] ^ w[60]) & 0x20000000u) != 0
                || ((w[40] ^ (w[44] >> 25)) & 0x8u) != 0
                || ((w[40] ^ (w[44] >> 25)) & 0x10u) != 0
                || ((w[39] ^ (w[44] << 2)) & 0x40000000u) == 0))
        {
            mask &= ~0x08000000u;
        }

        if ((mask & 0x10000000u) != 0
            && (((w[58] ^ w[61]) & 0x20000000u) == 0
                || ((w[57] ^ (w[61] >> 25)) & 0x10u) != 0
                || ((w[41] ^ (w[45] >> 25)) & 0x8u) != 0
                || ((w[41] ^ (w[45] >> 25)) & 0x10u) != 0))
        {
            mask &= ~0x10000000u;
        }

        if ((mask & 0x20000000u) != 0
            && (((w[58] ^ (w[62] >> 25)) & 0x10u) != 0
                || ((w[42] ^ (w[46] >> 25)) & 0x8u) != 0
                || ((w[42] ^ (w[46] >> 25)) & 0x10u) != 0))
        {
            mask &= ~0x20000000u;
        }

        if ((mask & 0x40000000u) != 0
            && (((w[59] ^ (w[63] >> 25)) & 0x10u) != 0
                || ((w[57] ^ (w[59] >> 25)) & 0x10u) != 0
                || ((w[43] ^ (w[47] >> 25)) & 0x8u) != 0
                || ((w[43] ^ (w[47] >> 25)) & 0x10u) != 0))
        {
            mask &= ~0x40000000u;
        }

        if ((mask & 0x80000000u) != 0
            && (((w[60] ^ (w[64] >> 25)) & 0x10u) != 0
                || ((w[44] ^ (w[48] >> 25)) & 0x8u) != 0
                || ((w[44] ^ (w[48] >> 25)) & 0x10u) != 0))
        {
            mask &= ~0x80000000u;
        }

        mask &= (~((w[40] ^ w[42]) >> 2)) | ~0x00000010u;
        mask &= (((w[36] ^ w[37]) << 7)) | ~0x00000800u;
        mask &= (((w[43] ^ w[51]) << 11)) | ~0x00001000u;
        mask &= (((w[37] ^ w[38]) << 9)) | ~0x00002000u;
        mask &= (((w[38] ^ w[39]) << 11)) | ~0x00008000u;
        mask &= (((w[47] ^ w[51]) << 17)) | ~0x00040000u;
        return mask;
    }
}
