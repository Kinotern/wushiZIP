using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;

namespace WushiZip.Core;

// Wire format shared with Android EncEncoder / EncAdapter. The caller owns private staging.
internal static class SseContainer
{
    internal static readonly string[] Algorithms = ["AES-256", "RC6-256", "Serpent-256", "Blowfish", "Twofish-256", "GOST 28147", "Blowfish-448", "Threefish-1024", "Shacal-2", "Paranoia Cascade"];
    private static readonly int[] KeySizes = [32,32,32,32,32,32,56,128,64,256];
    private static readonly int[] NonceSizes = [16,16,16,8,16,8,8,128,32,192];

    private static byte[] Expand(IDigest digest, byte[] secret, string label, int length)
    {
        var hkdf = new HkdfBytesGenerator(digest);
        hkdf.Init(new HkdfParameters(secret, Encoding.ASCII.GetBytes(label + "Salt"), Encoding.ASCII.GetBytes(label + "Info")));
        var result = new byte[length];
        hkdf.GenerateBytes(result, 0, length);
        return result;
    }

    private static byte[] PasswordBytes(string password)
    {
        // Java codePointAt advances by one UTF-16 position, including the trailing surrogate.
        var text = new StringBuilder();
        for (int i = 0; i < password.Length; i++)
        {
            int c = char.IsSurrogatePair(password, i) ? char.ConvertToUtf32(password, i) : password[i];
            if (c is >= 32 and <= 126) text.Append((char)c);
            else text.Append(c.ToString(CultureInfo.InvariantCulture));
        }
        return Encoding.UTF8.GetBytes(text.ToString());
    }

    private static IBlockCipher Engine(int code) => code switch
    {
        // SSE uses the original BC Serpent byte order, now named Tnepres.
        0 => new AesEngine(), 1 => new RC6Engine(), 2 => new TnepresEngine(),
        3 or 6 => new BlowfishEngine(), 4 => new TwofishEngine(), 5 => new Gost28147Engine(),
        7 => new ThreefishEngine(1024),
        _ => throw new IOException("不支持此 ENC 算法。")
    };

    public static async Task ProcessAsync(string input, string output, string password, bool encrypt, int version,
        int algorithm, IProgress<ArchiveProgress>? progress, CancellationToken token)
    {
        if (string.IsNullOrEmpty(password)) throw new IOException("请输入 ENC 密码。");
        token.ThrowIfCancellationRequested();
        await using var source = File.OpenRead(input);
        byte[] header = [(byte)'S',(byte)'S',(byte)'E',(byte)'F',(byte)'E',(byte)version,(byte)algorithm,0];
        byte[] salt = new byte[32];
        if (encrypt) RandomNumberGenerator.Fill(salt);
        else
        {
            if (source.Length < 104) throw new IOException("ENC 文件不完整。");
            await source.ReadExactlyAsync(header, token);
            await source.ReadExactlyAsync(salt, token);
            version = header[5]; algorithm = header[6];
        }
        if (!header.AsSpan(0,5).SequenceEqual("SSEFE"u8) || version is not (3 or 4) || (uint)algorithm >= Algorithms.Length)
            throw new IOException("需要 Paranoia/SSE v3 或 v4 格式的 ENC 文件。");
        int time = header[7] & 15, memory = header[7] >> 4;
        if (time > 4 || memory > 3 || time + memory > 5) throw new IOException("此 ENC 的内存或计算参数超出设备限制。");
        byte[] secret = PasswordBytes(password), master = new byte[256], seed = [], key = [], nonce = [], auth = [];
        byte[] buffer = new byte[131072];
        try
        {
            progress?.Report(new("正在准备 ENC 密钥", 0));
            seed = Expand(new SkeinDigest(1024,1024), secret, "memory", 256);
            var kdf = new Argon2BytesGenerator();
            kdf.Init(new Argon2Parameters.Builder(Argon2Parameters.Argon2id).WithParallelism(4).WithSalt(salt)
                .WithIterations(10 << time).WithMemoryAsKB(10240 << memory).Build());
            kdf.GenerateBytes(seed, master);
            token.ThrowIfCancellationRequested();
            key = Expand(new Sha3Digest(512), master, "encKey", KeySizes[algorithm]);
            nonce = Expand(new Sha3Digest(512), master, "nonce", NonceSizes[algorithm]);
            auth = Expand(new Sha3Digest(512), master, "authKey", version == 3 ? 64 : 32);
            using var shacal = algorithm is 8 or 9 ? new Shacal2Engine() : null;
            // Key and nonce slices follow Android EncEncoder.streams; apply the cascade in reverse order.
            int[] codes = algorithm == 9 ? [7, 2, 0, 8] : [algorithm];
            var ciphers = new SicBlockCipher[codes.Length];
            int keyOffset = 0, nonceOffset = 0;
            for (int i = 0; i < codes.Length; i++)
            {
                int code = codes[i];
                var stream = new SicBlockCipher(code == 8 ? shacal! : Engine(code));
                var part = new KeyParameter(key, keyOffset, KeySizes[code]);
                stream.Init(true, new ParametersWithIV(part, nonce, nonceOffset, NonceSizes[code]));
                ciphers[codes.Length - i - 1] = stream;
                keyOffset += KeySizes[code];
                nonceOffset += NonceSizes[code];
            }
            IDigest mac;
            if (version == 4)
            {
                var blake = new Blake3Digest();
                blake.Init(Blake3Parameters.Key(auth));
                mac = blake;
            }
            else mac = new Blake2bDigest(auth, 32, null, null);
            mac.BlockUpdate(nonce); mac.BlockUpdate(header); mac.BlockUpdate(salt);
            await using var target = File.Open(output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            if (encrypt)
            {
                await target.WriteAsync(header, token);
                await target.WriteAsync(salt, token);
                const string alphabet = "abcdefghijklmnopqrstuvwxyz0123456789";
                for (int i = 0; i < 32; i++) buffer[i] = (byte)alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
            }
            // The 32-byte prefix is part of the same stream, even for 128-byte Threefish blocks.
            long length = encrypt ? source.Length + 32 : source.Length - 72;
            long done = 0;
            int lastPercent = -1;
            while (done < length)
            {
                token.ThrowIfCancellationRequested();
                int count = (int)Math.Min(buffer.Length, length - done);
                int prefix = done == 0 ? 32 : 0;
                int offset = encrypt ? prefix : 0;
                await source.ReadExactlyAsync(buffer.AsMemory(offset, count - offset), token);
                if (!encrypt) mac.BlockUpdate(buffer, 0, count);
                foreach (var cipher in ciphers)
                    for (int pos = 0; pos < count; pos += cipher.GetBlockSize()) cipher.ProcessBlock(buffer, pos, buffer, pos);
                if (encrypt) mac.BlockUpdate(buffer, 0, count);
                int skip = encrypt ? 0 : prefix;
                await target.WriteAsync(buffer.AsMemory(skip, count - skip), token);
                done += count;
                int percent = (int)(done * 99 / length);
                if (percent != lastPercent) progress?.Report(new(encrypt ? "ENC 加密" : "ENC 解密", percent));
                lastPercent = percent;
            }
            var tag = new byte[32];
            mac.DoFinal(tag, 0);
            if (encrypt) await target.WriteAsync(tag, token);
            else
            {
                var expected = new byte[32];
                await source.ReadExactlyAsync(expected, token);
                if (!CryptographicOperations.FixedTimeEquals(tag, expected)) throw new InvalidDataException("ENC 密码不正确或文件已损坏。");
            }
        }
        finally
        {
            foreach (var bytes in new[] { secret, master, seed, key, nonce, auth, buffer }) CryptographicOperations.ZeroMemory(bytes);
        }
    }
}
