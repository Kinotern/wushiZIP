using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Parameters;

namespace WushiZip.Core;

// Port of android/android/enc-src/sse/org/bouncycastle/crypto/engines/Shacal2Engine.java.
// Copyright The Legion of the Bouncy Castle Inc.; see BouncyCastle.LICENSE.md.
// SSE uses only the forward block operation for SIC in both directions.
internal sealed class Shacal2Engine : IBlockCipher, IDisposable
{
    private static ReadOnlySpan<uint> K =>
    [
        0x428a2f98, 0x71374491, 0xb5c0fbcf, 0xe9b5dba5, 0x3956c25b, 0x59f111f1, 0x923f82a4, 0xab1c5ed5,
        0xd807aa98, 0x12835b01, 0x243185be, 0x550c7dc3, 0x72be5d74, 0x80deb1fe, 0x9bdc06a7, 0xc19bf174,
        0xe49b69c1, 0xefbe4786, 0x0fc19dc6, 0x240ca1cc, 0x2de92c6f, 0x4a7484aa, 0x5cb0a9dc, 0x76f988da,
        0x983e5152, 0xa831c66d, 0xb00327c8, 0xbf597fc7, 0xc6e00bf3, 0xd5a79147, 0x06ca6351, 0x14292967,
        0x27b70a85, 0x2e1b2138, 0x4d2c6dfc, 0x53380d13, 0x650a7354, 0x766a0abb, 0x81c2c92e, 0x92722c85,
        0xa2bfe8a1, 0xa81a664b, 0xc24b8b70, 0xc76c51a3, 0xd192e819, 0xd6990624, 0xf40e3585, 0x106aa070,
        0x19a4c116, 0x1e376c08, 0x2748774c, 0x34b0bcb5, 0x391c0cb3, 0x4ed8aa4a, 0x5b9cca4f, 0x682e6ff3,
        0x748f82ee, 0x78a5636f, 0x84c87814, 0x8cc70208, 0x90befffa, 0xa4506ceb, 0xbef9a3f7, 0xc67178f2
    ];
    private readonly uint[] schedule = new uint[64];
    private bool initialized;
    public string AlgorithmName => "Shacal2";
    public int GetBlockSize() => 32;

    public void Init(bool forEncryption, ICipherParameters parameters)
    {
        Dispose();
        if (!forEncryption || parameters is not KeyParameter key || key.KeyLength != 64)
            throw new ArgumentException("SSE SHACAL-2 requires a 512-bit key and forward mode.");
        byte[] bytes = key.GetKey();
        try
        {
            for (int i = 0; i < 16; i++) schedule[i] = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(i * 4));
            for (int i = 16; i < schedule.Length; i++)
            {
                uint x = schedule[i - 2], y = schedule[i - 15];
                schedule[i] = unchecked((BitOperations.RotateRight(x, 17) ^ BitOperations.RotateRight(x, 19) ^ (x >> 10))
                    + schedule[i - 7] + (BitOperations.RotateRight(y, 7) ^ BitOperations.RotateRight(y, 18) ^ (y >> 3))
                    + schedule[i - 16]);
            }
            initialized = true;
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public int ProcessBlock(byte[] input, int inOff, byte[] output, int outOff) =>
        ProcessBlock(input.AsSpan(inOff), output.AsSpan(outOff));

    public int ProcessBlock(ReadOnlySpan<byte> input, Span<byte> output)
    {
        if (!initialized) throw new InvalidOperationException("Uninitialized SHACAL-2 engine.");
        if (input.Length < 32 || output.Length < 32) throw new ArgumentException("Incomplete SHACAL-2 block.");
        Span<uint> b = stackalloc uint[8];
        for (int i = 0; i < 8; i++) b[i] = BinaryPrimitives.ReadUInt32BigEndian(input[(4 * i)..]);
        for (int i = 0; i < 64; i++)
        {
            uint e = b[4], a = b[0];
            uint t = unchecked((BitOperations.RotateRight(e, 6) ^ BitOperations.RotateRight(e, 11) ^ BitOperations.RotateRight(e, 25))
                + ((e & b[5]) ^ (~e & b[6])) + b[7] + K[i] + schedule[i]);
            b[7] = b[6]; b[6] = b[5]; b[5] = e; b[4] = unchecked(b[3] + t);
            b[3] = b[2]; b[2] = b[1]; b[1] = a;
            b[0] = unchecked(t + (BitOperations.RotateRight(a, 2) ^ BitOperations.RotateRight(a, 13) ^ BitOperations.RotateRight(a, 22))
                + ((a & b[2]) ^ (a & b[3]) ^ (b[2] & b[3])));
        }
        for (int i = 0; i < 8; i++) BinaryPrimitives.WriteUInt32BigEndian(output[(4 * i)..], b[i]);
        CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(b));
        return 32;
    }

    public void Dispose()
    {
        CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(schedule.AsSpan()));
        initialized = false;
    }
}
