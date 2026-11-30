using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace PS3DiscToPkg.Core;

/// <summary>
/// Fast generator for the debug-PKG key stream: SHA1 of a 64 byte context whose last
/// 8 bytes are a big-endian block counter. Specialised SHA1 (fixed length, constant
/// padding block, first 14 message words pre-parsed) - avoids the per-call overhead of
/// the platform SHA1 APIs, which dominated conversion time.
/// </summary>
internal sealed class DebugKeystream
{
    private readonly uint[] _w0 = new uint[14];

    public DebugKeystream(ReadOnlySpan<byte> key16)
    {
        Span<byte> ctx = stackalloc byte[64];
        ctx.Clear();
        key16[..8].CopyTo(ctx);
        key16[..8].CopyTo(ctx[8..]);
        key16[8..16].CopyTo(ctx[16..]);
        key16[8..16].CopyTo(ctx[24..]);
        for (int i = 0; i < 14; i++) _w0[i] = BinaryPrimitives.ReadUInt32BigEndian(ctx[(i * 4)..]);
    }

    /// <summary>Writes the first 16 bytes of SHA1(ctx with counter) into <paramref name="out16"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void Block(ulong counter, Span<byte> out16)
    {
        Span<uint> w = stackalloc uint[80];
        for (int i = 0; i < 14; i++) w[i] = _w0[i];
        w[14] = (uint)(counter >> 32);
        w[15] = (uint)counter;
        uint a = 0x67452301, b = 0xEFCDAB89, c = 0x98BADCFE, d = 0x10325476, e = 0xC3D2E1F0;
        Compress(w, ref a, ref b, ref c, ref d, ref e);

        // Second (padding) block: 0x80, zeros, bit length 512.
        w.Clear();
        w[0] = 0x80000000;
        w[15] = 512;
        Compress(w, ref a, ref b, ref c, ref d, ref e);

        BinaryPrimitives.WriteUInt32BigEndian(out16, a);
        BinaryPrimitives.WriteUInt32BigEndian(out16[4..], b);
        BinaryPrimitives.WriteUInt32BigEndian(out16[8..], c);
        BinaryPrimitives.WriteUInt32BigEndian(out16[12..], d);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Compress(Span<uint> w, ref uint h0, ref uint h1, ref uint h2, ref uint h3, ref uint h4)
    {
        for (int i = 16; i < 80; i++)
            w[i] = BitOperations.RotateLeft(w[i - 3] ^ w[i - 8] ^ w[i - 14] ^ w[i - 16], 1);

        uint a = h0, b = h1, c = h2, d = h3, e = h4, t;
        for (int i = 0; i < 20; i++)
        {
            t = BitOperations.RotateLeft(a, 5) + ((b & c) | (~b & d)) + e + 0x5A827999 + w[i];
            e = d; d = c; c = BitOperations.RotateLeft(b, 30); b = a; a = t;
        }
        for (int i = 20; i < 40; i++)
        {
            t = BitOperations.RotateLeft(a, 5) + (b ^ c ^ d) + e + 0x6ED9EBA1 + w[i];
            e = d; d = c; c = BitOperations.RotateLeft(b, 30); b = a; a = t;
        }
        for (int i = 40; i < 60; i++)
        {
            t = BitOperations.RotateLeft(a, 5) + ((b & c) | (b & d) | (c & d)) + e + 0x8F1BBCDC + w[i];
            e = d; d = c; c = BitOperations.RotateLeft(b, 30); b = a; a = t;
        }
        for (int i = 60; i < 80; i++)
        {
            t = BitOperations.RotateLeft(a, 5) + (b ^ c ^ d) + e + 0xCA62C1D6 + w[i];
            e = d; d = c; c = BitOperations.RotateLeft(b, 30); b = a; a = t;
        }
        h0 += a; h1 += b; h2 += c; h3 += d; h4 += e;
    }
}
