using System.Text;

namespace WushiZip.Core;

public static class ZipPasswordEncoding
{
    public const int Default = 65001;
    public static IReadOnlyList<(int CodePage, string Name)> Choices { get; } =
    [
        (Default, "UTF-8"), (936, "GBK"), (54936, "GB18030"), (932, "Shift_JIS（日文）"), (950, "Big5（繁体中文）"),
        (1200, "UTF-16LE"), (1201, "UTF-16BE"), (12000, "UTF-32LE"), (12001, "UTF-32BE"),
        (51949, "EUC-KR（韩文）"), (1252, "Windows-1252"), (437, "IBM437"), (28591, "ISO-8859-1")
    ];

    static ZipPasswordEncoding() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    internal static Encoding Resolve(int page, string password)
    {
        if (!Choices.Any(c => c.CodePage == page)) throw new IOException("不支持此 ZIP 密码编码。");
        try
        {
            var encoding = Encoding.GetEncoding(page, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            if (encoding.GetByteCount(password) > 99) throw new IOException("ZIP 密码按所选编码不能超过 99 字节。");
            return encoding;
        }
        catch (EncoderFallbackException) { throw new IOException("所选编码无法表示此密码，请更换 ZIP 密码编码。"); }
    }
}
