namespace AudioPilot.Logging;

/// <summary>Charge the concrete length once and ignore later appends to a shared log.</summary>
internal sealed class ExportReadBudget(long remaining = 64L * 1024 * 1024)
{
    internal Stream? Open(Stream source)
    {
        long length = source.Length;
        if (length > LogArchiveExportService.MaxExportedLogFileBytes || length > remaining) return null;
        remaining -= length;
        return new Snapshot(source, length);
    }

    // Ownership of the verified file handle stays with the caller.
    private sealed class Snapshot(Stream source, long length) : Stream
    {
        private long _remaining = length;
        public override bool CanRead => true;
        public override bool CanWrite => false;
        public override bool CanSeek => false;
        public override long Length { get; } = length;
        public override long Position { get => Length - _remaining; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            int read = source.Read(buffer[..(int)Math.Min(buffer.Length, _remaining)]);
            _remaining -= read;
            return read;
        }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
