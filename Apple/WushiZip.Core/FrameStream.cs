using System.IO.Compression;
using System.Runtime.InteropServices;

namespace WushiZip.Core;

internal static partial class PortableNative
{
    [DllImport(Library)] private static extern IntPtr wz_frame_open(int codec, int encoding);
    [DllImport(Library)] private static extern void wz_frame_close(IntPtr frame);
    [DllImport(Library)] private static extern int wz_frame_write(IntPtr frame, int mode, int level,
        byte[] source, int count, [Out] byte[] destination, int capacity);
    [DllImport(Library)] private static extern int wz_frame_read(IntPtr frame, byte[] input, int offset,
        ref int available, [Out] byte[] output, ref int space);

    internal sealed class FrameStream : Stream
    {
        private readonly Stream file;
        private readonly byte[] input = new byte[262144], output = new byte[1048576];
        private int start, end, available, consumed;
        private bool boundary, failed;
        private IntPtr frame;
        public override bool CanWrite { get; }
        public override bool CanRead => !CanWrite;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Flush() => file.Flush();

        public FrameStream(Stream file, int codec, CompressionLevel? level = null)
        {
            this.file = file;
            CanWrite = level.HasValue;
            frame = wz_frame_open(codec, CanWrite ? 1 : 0);
            if (frame == IntPtr.Zero) throw new IOException("无法初始化压缩流。");
            if (!CanWrite) return;
            int quality = level switch { CompressionLevel.Fastest => 1, CompressionLevel.SmallestSize => 9, _ => 5 };
            try { Emit(0, 0, codec == 6 ? quality + 9 : quality); }
            catch { wz_frame_close(frame); frame = IntPtr.Zero; throw; }
        }
        private void Emit(int mode, int count, int level = 0)
        {
            int n = wz_frame_write(frame, mode, level, input, count, output, output.Length);
            if (n < 0) throw new IOException("写入压缩帧失败。");
            if (n > 0) file.Write(output, 0, n);
        }
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            ObjectDisposedException.ThrowIf(frame == IntPtr.Zero, this);
            if (!CanWrite) throw new NotSupportedException();
            while (!buffer.IsEmpty)
            {
                int n = Math.Min(input.Length, buffer.Length);
                buffer[..n].CopyTo(input);
                try { Emit(1, n); }
                catch { failed = true; throw; }
                buffer = buffer[n..];
            }
        }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            ObjectDisposedException.ThrowIf(frame == IntPtr.Zero, this);
            if (CanWrite) throw new NotSupportedException();
            if (buffer.IsEmpty) return 0;
            while (start == end)
            {
                if (consumed == available)
                {
                    available = file.Read(input);
                    consumed = 0;
                    if (available == 0 && boundary) return 0;
                }
                int used = available - consumed, size = output.Length;
                int status = wz_frame_read(frame, input, consumed, ref used, output, ref size);
                if (status < 0 || (used == 0 && size == 0)) throw new InvalidDataException("压缩帧损坏或不完整。");
                boundary = status == 0;
                consumed += used;
                start = 0;
                end = size;
            }
            int n = Math.Min(end - start, buffer.Length);
            output.AsSpan(start, n).CopyTo(buffer);
            start += n;
            return n;
        }
        protected override void Dispose(bool disposing)
        {
            if (frame != IntPtr.Zero)
            {
                try { if (disposing && CanWrite && !failed) Emit(2, 0); }
                finally { wz_frame_close(frame); frame = IntPtr.Zero; }
            }
            base.Dispose(disposing);
        }
    }
}
