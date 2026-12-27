using System.Security.Cryptography;

namespace WushiZip.Core;

public static class FileChecksums
{
    public static IReadOnlyList<string> Algorithms { get; } = ["SHA-256", "SHA-512", "SHA-1", "MD5", "CRC-32"];
    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(i =>
    {
        uint value = (uint)i;
        for (int bit = 0; bit < 8; bit++) value = (value >> 1) ^ ((value & 1) != 0 ? 0xedb88320u : 0u);
        return value;
    }).ToArray();

    internal static uint UpdateCrc(uint crc, ReadOnlySpan<byte> bytes)
    {
        foreach (byte value in bytes) crc = CrcTable[(byte)(crc ^ value)] ^ (crc >> 8);
        return crc;
    }

    public static async Task<string> ComputeAsync(string path, string algorithm, CancellationToken cancel = default)
    {
        await using var file = File.OpenRead(path);
        return await ComputeAsync(file, algorithm, cancel);
    }

    public static async Task<string> ComputeAsync(Stream file, string algorithm, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        if (!Algorithms.Contains(algorithm)) throw new ArgumentException("不支持此校验算法。", nameof(algorithm));
        if (algorithm != "CRC-32")
        {
            byte[] result = algorithm switch
            {
                "SHA-256" => await SHA256.HashDataAsync(file, cancel),
                "SHA-512" => await SHA512.HashDataAsync(file, cancel),
                "SHA-1" => await SHA1.HashDataAsync(file, cancel),
                _ => await MD5.HashDataAsync(file, cancel)
            };
            return Convert.ToHexString(result).ToLowerInvariant();
        }
        uint crc = uint.MaxValue;
        byte[] buffer = new byte[128 * 1024];
        int count;
        while ((count = await file.ReadAsync(buffer.AsMemory(), cancel).ConfigureAwait(false)) != 0)
            crc = UpdateCrc(crc, buffer.AsSpan(0, count));
        return (~crc).ToString("x8");
    }
}
