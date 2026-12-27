using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using SharpCompress.Compressors.LZMA;

namespace WushiZip.Core;

public static partial class ArchiveService
{
    private sealed record Packed(long Size, long Length, uint Crc, byte[] Properties, byte[]? IV, long Compressed);
    private static readonly byte[] SevenMagic = [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C];
    private static uint Crc(ReadOnlySpan<byte> bytes) => ~FileChecksums.UpdateCrc(uint.MaxValue, bytes);

    // 7zAes.cpp / 7zKeyDerivation.cpp: one random salt per archive and independent IVs per stream.
    private static Aes SevenAes(string password, byte[] salt, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] block = new byte[salt.Length + Encoding.Unicode.GetByteCount(password) + 8];
        salt.CopyTo(block, 0);
        Encoding.Unicode.GetBytes(password, block.AsSpan(salt.Length));
        try
        {
            for (int i = 0; i < 1 << 19; i++)
            {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                BinaryPrimitives.WriteInt64LittleEndian(block.AsSpan(block.Length - 8), i);
                hash.AppendData(block);
            }
            var cipher = Aes.Create();
            cipher.Padding = PaddingMode.Zeros;
            cipher.Mode = CipherMode.CBC;
            byte[] key = hash.GetHashAndReset();
            try { cipher.Key = key; }
            finally { CryptographicOperations.ZeroMemory(key); }
            return cipher;
        }
        finally { CryptographicOperations.ZeroMemory(block); }
    }

    // 7zFormat.txt: one independent LZMA folder per non-empty file.
    private static async Task WriteSevenAsync(List<FileItem> items, string path, int dictionary,
        string password, IProgress<ArchiveProgress>? progress, CancellationToken token)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        using var aes = password.Length == 0 ? null : SevenAes(password, salt, token);
        using var output = File.Open(path, FileMode.CreateNew, FileAccess.Write);
        output.Position = 32;
        var streams = new List<Packed>();
        var empty = new List<bool>();
        var emptyFiles = new List<bool>();
        byte[] buffer = new byte[131072];
        for (int i = 0; i < items.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var item = items[i];
            bool directory = item.EntryName.EndsWith('/');
            using var source = directory ? null : File.OpenRead(item.FullPath);
            bool noStream = source is null || source.Length == 0;
            empty.Add(noStream);
            if (noStream) { emptyFiles.Add(!directory); continue; }
            long start = output.Position;
            uint crc = uint.MaxValue;
            byte[] properties;
            byte[]? iv = aes == null ? null : RandomNumberGenerator.GetBytes(16);
            using var compressed = aes == null ? null : new FileStream(path + ".lzma", FileMode.CreateNew,
                FileAccess.ReadWrite, FileShare.None, 131072, FileOptions.DeleteOnClose | FileOptions.SequentialScan);
            using (var encoder = new LzmaStream(new LzmaEncoderProperties(false, dictionary), false, compressed ?? output))
            {
                properties = encoder.Properties;
                int read;
                while ((read = await source!.ReadAsync(buffer, token)) > 0)
                {
                    crc = FileChecksums.UpdateCrc(crc, buffer.AsSpan(0, read));
                    encoder.Write(buffer, 0, read);
                }
            }
            long compressedLength = compressed?.Length ?? output.Position - start;
            if (compressed != null)
            {
                compressed.Position = 0;
                aes!.IV = iv!;
                using var encryptor = aes.CreateEncryptor();
                using var encrypted = new CryptoStream(output, encryptor, CryptoStreamMode.Write, leaveOpen: true);
                await compressed.CopyToAsync(encrypted, token);
                await encrypted.FlushFinalBlockAsync(token);
            }
            streams.Add(new(output.Position - start, source!.Length, ~crc, properties, iv, compressedLength));
            progress?.Report(new("正在创建 7Z", (i + 1) * 99 / items.Count));
        }
        using var header = new MemoryStream();
        using var writer = new BinaryWriter(header, Encoding.Unicode, leaveOpen: true);
        void Bytes(params byte[] values) => writer.Write(values);
        void AesCoder(byte[] iv)
        {
            Bytes(0x24, 6, 0xf1, 7, 1, 34, 0xd3, 0xff);
            Bytes(salt); Bytes(iv);
        }
        void Number(long n)
        {
            if (n < 128) writer.Write((byte)n);
            else { writer.Write((byte)0xff); writer.Write(n); }
        }
        void Flags(byte id, List<bool> flags)
        {
            byte[] bits = new byte[(flags.Count + 7) / 8];
            for (int i = 0; i < flags.Count; i++) if (flags[i]) bits[i / 8] |= (byte)(128 >> (i % 8));
            Bytes(id); Number(bits.Length); Bytes(bits);
        }
        Bytes(1);
        if (streams.Count != 0)
        {
            Bytes(4, 6, 0); Number(streams.Count); Bytes(9);
            foreach (var stream in streams) Number(stream.Size);
            Bytes(0, 7, 11); Number(streams.Count); Bytes(0);
            foreach (var stream in streams)
            {
                if (stream.IV != null) { Bytes(2); AesCoder(stream.IV); }
                else Bytes(1);
                Bytes(0x23, 3, 1, 1); Number(stream.Properties.Length); Bytes(stream.Properties);
                if (stream.IV != null) Bytes(1, 0); // LZMA consumes the AES output.
            }
            Bytes(12);
            foreach (var stream in streams)
            {
                if (stream.IV != null) Number(stream.Compressed);
                Number(stream.Length);
            }
            Bytes(10, 1);
            foreach (var stream in streams) writer.Write(stream.Crc);
            Bytes(0, 8, 0, 0);
        }
        Bytes(5); Number(items.Count);
        if (emptyFiles.Count != 0) { Flags(14, empty); Flags(15, emptyFiles); }
        byte[] names = Encoding.Unicode.GetBytes(string.Concat(items.Select(item => item.EntryName.TrimEnd('/') + "\0")));
        Bytes(17); Number(names.Length + 1); Bytes(0); Bytes(names); Bytes(0, 0);
        byte[] end = header.ToArray();
        if (aes != null)
        {
            byte[] iv = RandomNumberGenerator.GetBytes(16);
            long offset = output.Position - 32;
            var encoded = aes.EncryptCbc(end, iv, PaddingMode.Zeros);
            await output.WriteAsync(encoded, token);
            header.SetLength(0);
            Bytes(0x17, 6); Number(offset); Bytes(1, 9); Number(encoded.Length);
            Bytes(0, 7, 11, 1, 0, 1); AesCoder(iv);
            Bytes(12); Number(end.Length); Bytes(10, 1); writer.Write(Crc(end)); Bytes(0, 0);
            end = header.ToArray();
        }
        byte[] startHeader = new byte[32];
        SevenMagic.CopyTo(startHeader, 0);
        startHeader[7] = 4;
        BinaryPrimitives.WriteInt64LittleEndian(startHeader.AsSpan(12), output.Position - 32);
        BinaryPrimitives.WriteInt64LittleEndian(startHeader.AsSpan(20), end.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(startHeader.AsSpan(28), Crc(end));
        BinaryPrimitives.WriteUInt32LittleEndian(startHeader.AsSpan(8), Crc(startHeader.AsSpan(12)));
        await output.WriteAsync(end, token);
        output.Position = 0;
        await output.WriteAsync(startHeader, token);
    }
}
