using PdfLexer.Parsers.Structure;
using PdfLexer.Serializers;
using System;
using System.IO;

namespace PdfLexer.IO;

internal abstract class StreamBase : IPdfDataSource
{
    public long TotalBytes { get; }


    public PdfDocument Document => _doc;
    private readonly PdfDocument _doc;

    protected Stream _stream;
    private readonly bool _leaveOpen;

    public StreamBase(PdfDocument doc, Stream stream, bool leaveOpen)
    {
        if (!stream.CanSeek)
        {
            throw new NotSupportedException("Streams must be seekable.");
        }
        TotalBytes = stream.Length;
        _doc = doc;
        _stream = stream;
        _leaveOpen = leaveOpen;
    }
    public void CopyData(long startPosition, int requiredBytes, Stream stream)
    {
        if (startPosition < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(startPosition));
        }
        if (requiredBytes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(requiredBytes));
        }
        if (startPosition > TotalBytes || requiredBytes > TotalBytes - startPosition)
        {
            throw new PdfLexerException("More data requested from data source than available.");
        }
        if (requiredBytes == 0)
        {
            return;
        }
        using var sub = new SubStream(_stream, startPosition, requiredBytes, false);
        sub.CopyTo(stream);
    }

    public bool Disposed { get; private set; }

    public abstract bool IsEncrypted { get; }

    public void Dispose()
    {
        if (!_leaveOpen) { _stream?.Dispose(); }
        _stream = null!;
        Disposed = true;
    }
    public abstract IPdfObject GetIndirectObject(ParsingContext ctx, XRefEntry xref);

    public abstract void CopyIndirectObject(ParsingContext ctx, XRefEntry xref, WritingContext destination);

    public void GetData(ParsingContext ctx, long startPosition, int requiredBytes, out ReadOnlySpan<byte> buffer)
    {
        if (startPosition < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(startPosition));
        }
        if (requiredBytes < -1)
        {
            throw new ArgumentOutOfRangeException(nameof(requiredBytes));
        }
        if (startPosition > TotalBytes || requiredBytes > TotalBytes - startPosition)
        {
            throw new PdfLexerException("More data requested from data source than available.");
        }

        ctx.CurrentSource = this;
        ctx.CurrentOffset = startPosition;
        int toRead = requiredBytes == -1
            ? (int)Math.Min(TotalBytes - startPosition, int.MaxValue)
            : requiredBytes;
        if (toRead == 0)
        {
            buffer = ReadOnlySpan<byte>.Empty;
            return;
        }

        var data = new byte[toRead];
        _stream.Seek(startPosition, SeekOrigin.Begin);
        int total = 0;
        int read;
        while (total < toRead && (read = _stream.Read(data, total, toRead - total)) > 0)
        {
            total += read;
        }
        buffer = data.AsSpan(0, total);
    }

    public Stream GetDataAsStream(ParsingContext ctx, long startPosition, int desiredBytes)
    {
        if (startPosition < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(startPosition));
        }
        if (desiredBytes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(desiredBytes));
        }
        if (startPosition > TotalBytes || desiredBytes > TotalBytes - startPosition)
        {
            throw new PdfLexerException("More data requested from data source than available.");
        }
        ctx.CurrentSource = this;
        ctx.CurrentOffset = startPosition;
        return new SubStream(_stream, startPosition, desiredBytes, false);
    }

    public Stream GetStream(ParsingContext ctx, long startPosition)
    {
        if (startPosition < 0 || startPosition > TotalBytes)
        {
            throw new PdfLexerException("More data requested from data source than available.");
        }
        ctx.CurrentSource = this;
        ctx.CurrentOffset = startPosition;
        return new SubStream(_stream, startPosition, TotalBytes - startPosition, false);
    }
}
