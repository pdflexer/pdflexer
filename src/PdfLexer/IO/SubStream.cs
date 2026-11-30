namespace PdfLexer.IO;

// adapted from
// from https://social.msdn.microsoft.com/Forums/vstudio/en-US/c409b63b-37df-40ca-9322-458ffe06ea48/how-to-access-part-of-a-filestream-or-memorystream?forum=netfxbcl
internal class SubStream : Stream
{
    private Stream baseStream;
    private long length;
    private long position;
    private long subOffset;
    private readonly bool disposeMain;

    public SubStream(Stream baseStream, long offset, long length, bool disposeMain)
    {
        if (baseStream == null) throw new ArgumentNullException("baseStream");
        if (!baseStream.CanRead) throw new ArgumentException("can't read base stream");
        if (offset < 0) throw new ArgumentOutOfRangeException("offset");
        if (length < 0) throw new ArgumentOutOfRangeException("length");

        this.baseStream = baseStream;
        this.length = length;
        this.disposeMain = disposeMain;
        this.subOffset = offset;

        if (baseStream.CanSeek)
        {
            baseStream.Seek(offset, SeekOrigin.Begin);
        } else
        {
            throw new NotImplementedException("substream on unseekable");
        }
    }
    public override int Read(byte[] buffer, int offset, int count)
    {
        CheckDisposed();
        long remaining = length - position;
        if (remaining <= 0) return 0;
        if (remaining < count) count = (int)remaining;
        long target = subOffset + position;
        if (baseStream.Position != target)
        {
            baseStream.Seek(target, SeekOrigin.Begin);
        }
        int read = baseStream.Read(buffer, offset, count);
        position += read;
        return read;
    }
    public override int Read(Span<byte> buffer)
    {
        CheckDisposed();
        long remaining = length - position;
        if (remaining <= 0) return 0;
        if (remaining < buffer.Length) buffer = buffer.Slice(0, (int)remaining);
        long target = subOffset + position;
        if (baseStream.Position != target)
        {
            baseStream.Seek(target, SeekOrigin.Begin);
        }
        int read = baseStream.Read(buffer);
        position += read;
        return read;
    }
    public override int ReadByte()
    {
        CheckDisposed();
        if (position >= length) return -1;
        long target = subOffset + position;
        if (baseStream.Position != target)
        {
            baseStream.Seek(target, SeekOrigin.Begin);
        }
        int b = baseStream.ReadByte();
        if (b >= 0) position++;
        return b;
    }
    private void CheckDisposed()
    {
        if (baseStream == null) throw new ObjectDisposedException(GetType().Name);
    }
    public override long Length
    {
        get { return length; }
    }
    public override bool CanRead
    {
        get { return true; }
    }
    public override bool CanWrite
    {
        get { return false; }
    }
    public override bool CanSeek
    {
        get { return baseStream != null && baseStream.CanSeek; }
    }
    public override long Position
    {
        get
        {
            return position;
        }
        set
        {
            Seek(value, SeekOrigin.Begin);
        }
    }
    public override long Seek(long offset, SeekOrigin origin)
    {
        CheckDisposed();
        long target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => position + offset,
            SeekOrigin.End => length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin))
        };
        if (target < 0)
        {
            throw new IOException("Attempted to seek before the beginning of the stream.");
        }
        baseStream.Seek(subOffset + Math.Min(target, length), SeekOrigin.Begin);
        position = target;
        return position;
    }
    public override void SetLength(long value)
    {
        throw new NotSupportedException();
    }
    public override void Flush()
    {
        CheckDisposed();
        baseStream.Flush();
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing && disposeMain)
        {
            baseStream?.Dispose();
        }
        baseStream = null!;
        base.Dispose(disposing);
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        throw new NotImplementedException();
    }

    public void Reset(long offset, long length)
    {
        subOffset = offset;
        this.length = length;
        position = 0;
        baseStream.Seek(offset, SeekOrigin.Begin);
    }
}
