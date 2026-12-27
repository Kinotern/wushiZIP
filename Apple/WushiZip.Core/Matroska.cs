using System.Buffers.Binary;
using System.Security.Cryptography;

namespace WushiZip.Core;

// Only inspect Matroska metadata. Never scan encoded video for ZIP signatures.
internal static class Matroska
{
    const uint Segment = 0x18538067, Attachments = 0x1941a469, AttachedFile = 0x61a7,
        FileData = 0x465c, SeekHead = 0x114d9b74, Cues = 0x1c53bb6b, Cluster = 0x1f43b675;
    readonly record struct Element(uint Id, long Start, long Data, long End)
    {
        public long Size => End - Data;
    }

    static long Vint(Stream file, bool id, long end)
    {
        int first = file.ReadByte();
        if (first <= 0) throw new InvalidDataException("MKV 元素头无效。");
        int mask = 128, width = 1;
        while ((first & mask) == 0) { mask >>= 1; width++; }
        if (width > (id ? 4 : 8) || end - file.Position < width - 1) throw new InvalidDataException("MKV 元素头不完整。");
        long value = id ? first : first & (mask - 1);
        for (int i = 1; i < width; i++)
        {
            int b = file.ReadByte();
            if (b < 0) throw new EndOfStreamException();
            value = value * 256 + b;
        }
        return !id && value == (1L << (width * 7)) - 1 ? -1 : value;
    }

    static IEnumerable<Element> Elements(Stream file, long start, long end, CancellationToken token)
    {
        for (int i = 0; start < end; i++)
        {
            token.ThrowIfCancellationRequested();
            if (i >= 1000000) throw new InvalidDataException("MKV 元素数量过多。");
            file.Position = start;
            uint id = (uint)Vint(file, true, end);
            long size = Vint(file, false, end), data = file.Position;
            if (size == -1 && id == Segment) size = end - data;
            if (size < 0 || size > end - data) throw new InvalidDataException("MKV 元素长度未知或超出边界。");
            yield return new(id, start, data, data + size);
            start = data + size;
        }
    }

    static Element Header(Stream file, CancellationToken token)
    {
        using var parts = Elements(file, 0, file.Length, token).GetEnumerator();
        if (!parts.MoveNext() || parts.Current.Id != 0x1a45dfa3) throw new InvalidDataException("请选择有效的 MKV 视频。");
        while (parts.MoveNext()) if (parts.Current.Id == Segment) return parts.Current;
        throw new InvalidDataException("找不到 MKV Segment。");
    }

    static async Task CopyAsync(Stream from, Stream to, long start, long end, CancellationToken token)
    {
        from.Position = start;
        byte[] buffer = new byte[(int)Math.Min(262144, end - start)];
        while (start < end)
        {
            int n = await from.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, end - start)), token);
            if (n == 0) throw new EndOfStreamException();
            await to.WriteAsync(buffer.AsMemory(0, n), token);
            start += n;
        }
    }

    public static async Task ReadZipAsync(string source, string zip, CancellationToken token)
    {
        using var input = File.OpenRead(source);
        var segment = Header(input, token);
        Element? found = null;
        byte[] prefix = new byte[4];
        foreach (var group in Elements(input, segment.Data, segment.End, token).Where(e => e.Id == Attachments))
        foreach (var item in Elements(input, group.Data, group.End, token).Where(e => e.Id == AttachedFile))
        foreach (var field in Elements(input, item.Data, item.End, token).Where(e => e.Id == FileData && e.Size >= 4))
        {
            input.Position = field.Data;
            input.ReadExactly(prefix);
            if (BinaryPrimitives.ReadUInt32LittleEndian(prefix) is not (0x04034b50 or 0x06054b50)) continue;
            if (found.HasValue) throw new IOException("MKV 包含多个 ZIP 附件，请分别导出后打开。");
            found = field;
        }
        var data = found ?? throw new IOException("MKV 中未找到 ZIP 附件。");
        using var target = File.Open(zip, FileMode.CreateNew, FileAccess.Write);
        await CopyAsync(input, target, data.Data, data.End, token);
    }

    static void WriteHeader(Stream output, uint id, long size)
    {
        if (size < 0 || size >= (1L << 56) - 1) throw new IOException("MKV 附件过大。");
        Span<byte> bytes = stackalloc byte[12];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, id);
        BinaryPrimitives.WriteInt64BigEndian(bytes[4..], size | 1L << 56);
        output.Write(bytes[(id > 65535 ? 0 : id > 255 ? 2 : 3)..]);
    }

    static void Field(Stream output, uint id, ReadOnlySpan<byte> value)
    {
        WriteHeader(output, id, value.Length);
        output.Write(value);
    }

    static byte[] SeekTable(Dictionary<uint, long> positions)
    {
        using var table = new MemoryStream();
        Span<byte> data = stackalloc byte[8];
        foreach (var (id, offset) in positions)
        {
            WriteHeader(table, 0x4dbb, 32);
            BinaryPrimitives.WriteUInt32BigEndian(data, id);
            Field(table, 0x53ab, data[..4]);
            BinaryPrimitives.WriteInt64BigEndian(data, offset);
            Field(table, 0x53ac, data);
        }
        using var result = new MemoryStream();
        Field(result, SeekHead, table.ToArray());
        return result.ToArray();
    }

    public static async Task AttachAsync(string zip, string output, string cover, CancellationToken token)
    {
        using var video = File.OpenRead(cover);
        using var payload = File.OpenRead(zip);
        var segment = Header(video, token);
        if (segment.End != video.Length) throw new IOException("封面包含额外片段，请使用单段 MKV。");
        var offsets = new Dictionary<uint, long>();
        long prefix = 0;
        bool leading = true, cluster = false, preserve = true;
        foreach (var e in Elements(video, segment.Data, segment.End, token))
        {
            if (e.Id == Attachments) throw new IOException("此 MKV 已有附件，请更换封面或恢复默认。");
            if (leading && e.Id is SeekHead or 0xec or 0xbf) { prefix = e.End - segment.Data; continue; }
            leading = false;
            if (e.Id == Cluster) cluster = true;
            if (e.Id is SeekHead or 0xbf) preserve = false;
            if (e.Id is 0x1549a966 or 0x1654ae6b or 0x1043a770 or 0x1254c367 or Cues)
                offsets.TryAdd(e.Id, e.Start - segment.Data);
        }
        if (!cluster || !offsets.ContainsKey(0x1654ae6b)) throw new IOException("MKV 封面缺少轨道或媒体数据。");
        using var meta = new MemoryStream();
        Field(meta, 0x466e, "payload.zip"u8);
        Field(meta, 0x4660, "application/zip"u8);
        Field(meta, 0x46ae, RandomNumberGenerator.GetBytes(8));
        WriteHeader(meta, FileData, payload.Length);
        long itemSize = meta.Length + payload.Length;
        using var target = File.Open(output, FileMode.CreateNew, FileAccess.Write);
        await CopyAsync(video, target, 0, segment.Start, token);
        offsets[Attachments] = segment.Size;
        byte[] seek = SeekTable(offsets);
        if (preserve && prefix >= seek.Length + 9)
        {
            // Use reserved padding so the original cluster offsets and cues remain valid.
            WriteHeader(target, Segment, segment.Size + 22 + itemSize);
            target.Write(seek);
            WriteHeader(target, 0xec, prefix - seek.Length - 9);
            target.Position += prefix - seek.Length - 9;
            await CopyAsync(video, target, segment.Data + prefix, segment.End, token);
        }
        else
        {
            // No index space: put the attachment before the first cluster, omitting stale offsets.
            long header = target.Position;
            WriteHeader(target, Segment, 0);
            long start = target.Position;
            bool written = false;
            foreach (var e in Elements(video, segment.Data, segment.End, token))
            {
                if (e.Id is SeekHead or Cues or 0xbf) continue;
                if (e.Id == Cluster && !written) { await WriteAttachment(); written = true; }
                await CopyAsync(video, target, e.Start, e.End, token);
            }
            long size = target.Position - start;
            target.Position = header;
            WriteHeader(target, Segment, size);
            return;
        }
        await WriteAttachment();

        async Task WriteAttachment()
        {
            WriteHeader(target, Attachments, 10 + itemSize);
            WriteHeader(target, AttachedFile, itemSize);
            target.Write(meta.ToArray());
            await CopyAsync(payload, target, 0, payload.Length, token);
        }
    }
}
