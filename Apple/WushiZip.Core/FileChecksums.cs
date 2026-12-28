namespace WushiZip.Core;

public static class FileChecksums
{
    private static readonly Lazy<string[]> Ids = new(PortableNative.AlgorithmNames);
    internal static string AlgorithmId(string algorithm)
    {
        int index = Array.FindIndex(Ids.Value, id => id.Equals(algorithm, StringComparison.OrdinalIgnoreCase));
        if (index < 0) index = Array.IndexOf(Algorithms.ToArray(), algorithm);
        if (index < 0) throw new ArgumentException("不支持此校验算法。", nameof(algorithm));
        return Ids.Value[index];
    }
    public static IReadOnlyList<string> Algorithms => Ids.Value.Select(id => id switch
    {
        "SHA256" => "SHA-256", "SHA512" => "SHA-512", "SHA384" => "SHA-384",
        "SHA1" => "SHA-1", "CRC32" => "CRC-32", _ => id
    }).ToArray();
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
        return await ComputeAsync(file, algorithm, cancel, Path.GetFileName(path));
    }

    public static async Task<string> ComputeAsync(Stream file, string algorithm, CancellationToken cancel = default, string? fileName = null)
    {
        cancel.ThrowIfCancellationRequested();
        int index = Array.IndexOf(Ids.Value, AlgorithmId(algorithm));
        if (Ids.Value[index] != "BTIH") return await PortableNative.DigestAsync(file, index, "", -1, cancel);
        if (string.IsNullOrEmpty(fileName)) throw new ArgumentException("BTIH 需要原始文件名。", nameof(fileName));
        if (!file.CanSeek)
        {
            await using var copy = new FileStream(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()),
                FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 131072, FileOptions.DeleteOnClose);
            await file.CopyToAsync(copy, cancel);
            copy.Position = 0;
            return await PortableNative.DigestAsync(copy, index, fileName, copy.Length, cancel);
        }
        return await PortableNative.DigestAsync(file, index, fileName, file.Length - file.Position, cancel);
    }
}
