using System.Runtime.InteropServices;
using System.Text;

namespace WushiZip.Core;

internal static partial class PortableNative
{
#if APPLE_STATIC
    private const string Library = "__Internal";
#else
    private const string Library = "wzportable";
#endif
    static PortableNative() => wz_init();

    [DllImport(Library)] private static extern void wz_init();
    [DllImport(Library)] private static extern IntPtr wz_name(int index);
    [DllImport(Library)] private static extern IntPtr wz_open(int index, [MarshalAs(UnmanagedType.LPUTF8Str)] string fileName, long length);
    [DllImport(Library)] private static extern int wz_update(IntPtr context, byte[] input, int size);
    [DllImport(Library)] private static extern int wz_final(IntPtr context, [Out] byte[] output);
    [DllImport(Library)] private static extern void wz_close(IntPtr context);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int wz_lpaq1(nint state, nint callback, int level, long length);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int wz_seven(nint state, nint callback, int mode,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string password, int count, byte[] names, long[] sizes,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string method, int level,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string solid, int threads,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string encryption, int encryptNames,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string filter, byte[] zipPassword, int zipLength);

    internal static string[] AlgorithmNames()
    {
        var names = new List<string>();
        while (Marshal.PtrToStringUTF8(wz_name(names.Count)) is string id) names.Add(id);
        return names.ToArray();
    }

    internal static async Task<string> DigestAsync(Stream input, int index, string fileName, long length, CancellationToken token)
    {
        var context = wz_open(index, fileName, length);
        if (context == IntPtr.Zero) throw new IOException("无法初始化校验算法。");
        try
        {
            byte[] buffer = new byte[256 * 1024];
            long total = 0;
            int count;
            while ((count = await input.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
            {
                token.ThrowIfCancellationRequested();
                if (wz_update(context, buffer, count) != 0) throw new IOException("读取数据计算校验码失败。");
                total += count;
            }
            token.ThrowIfCancellationRequested();
            if (length >= 0 && total != length) throw new IOException("读取期间文件大小发生变化，请重试。");
            byte[] output = new byte[129];
            int size = wz_final(context, output);
            if (size is <= 0 or > 128) throw new IOException("无法完成校验码计算。");
            return Encoding.ASCII.GetString(output, 0, size).ToLowerInvariant();
        }
        finally { wz_close(context); }
    }
}
