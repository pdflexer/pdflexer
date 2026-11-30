﻿using PdfLexer.Lexing;
using PdfLexer.Parsers.Structure;
using PdfLexer.Serializers;
using System.Diagnostics;

namespace PdfLexer.IO;

/// <summary>
/// Wrapper for pdf 1.5 object streams data
/// </summary>
internal class ObjectStreamDataSource : IPdfDataSource
{
    private byte[] _data;
    private readonly List<int> _offsets;
    private readonly int _start;
    private readonly int SourceObject;

    public ObjectStreamDataSource(PdfDocument doc, int sourceObject, byte[] data, List<int> oss, int start)
    {
        Document = doc;
        SourceObject = sourceObject;
        _data = data;
        _offsets = oss;
        _start = start;
    }
    public long TotalBytes => _data.Length;

    public bool Disposed { get; private set; }

    public bool IsEncrypted => false;

    public PdfDocument Document { get; }

    public void CopyData(long startPosition, int requiredBytes, Stream stream)
    {
        stream.Write(_data, (int)startPosition, requiredBytes);
    }

    public void GetData(ParsingContext ctx, long startPosition, int requiredBytes, out ReadOnlySpan<byte> buffer)
    {
        ctx.CurrentSource = this;
        ctx.CurrentOffset = startPosition;
        buffer = _data;
        buffer = buffer.Slice((int)startPosition, requiredBytes);
    }

    public Stream GetDataAsStream(ParsingContext ctx, long startPosition, int desiredBytes)
    {
        throw new NotImplementedException();
    }

    public Stream GetStream(ParsingContext ctx, long startPosition)
    {
        throw new NotImplementedException();
    }

    public IPdfObject GetIndirectObject(ParsingContext ctx, XRefEntry xref)
    {
        Debug.Assert(xref.ObjectStreamNumber == SourceObject);
        if (xref.ObjectIndex < 0 || xref.ObjectIndex >= _offsets.Count)
        {
            ctx.Error($"XRef stream entry {xref} index {xref.ObjectIndex} out of range (count {_offsets.Count})");
            return PdfNull.Value;
        }
        int rawOffset = _offsets[xref.ObjectIndex];
        if (rawOffset < 0)
        {
            ctx.Error($"XRef stream entry {xref} has invalid offset {rawOffset}");
            return PdfNull.Value;
        }
        long os = (long)rawOffset + _start;
        ReadOnlySpan<byte> data = _data;
        if (os < _start || os >= data.Length)
        {
            ctx.Error($"XRef stream entry {xref} past length of data: {data.Length}");
            return PdfNull.Value;
        }

        var prevSource = ctx.CurrentSource;
        var prevOffset = ctx.CurrentOffset;
        try
        {
            ctx.CurrentSource = this;
            ctx.CurrentOffset = os;
            data = data.Slice((int)os);
            return ctx.GetPdfItem(data, 0, out _, Document, Eagerness.FullEager);
        }
        finally
        {
            ctx.CurrentSource = prevSource;
            ctx.CurrentOffset = prevOffset;
        }
    }

    public void CopyIndirectObject(ParsingContext ctx, XRefEntry xref, WritingContext destination)
    {
        if (xref.ObjectIndex < 0 || xref.ObjectIndex >= _offsets.Count)
        {
            ctx.Error($"XRef stream entry {xref} index {xref.ObjectIndex} out of range (count {_offsets.Count})");
            destination.SerializeObject(PdfNull.Value);
            return;
        }
        int rawOffset = _offsets[xref.ObjectIndex];
        if (rawOffset < 0)
        {
            ctx.Error($"XRef stream entry {xref} has invalid offset {rawOffset}");
            destination.SerializeObject(PdfNull.Value);
            return;
        }
        long os = (long)rawOffset + _start;
        ReadOnlySpan<byte> data = _data;
        if (os < _start || os >= data.Length)
        {
            ctx.Error($"XRef stream entry {xref} past length of data: {data.Length}");
            destination.SerializeObject(PdfNull.Value);
            return;
        }

        var prevSource = ctx.CurrentSource;
        var prevOffset = ctx.CurrentOffset;
        try
        {
            ctx.CurrentSource = this;
            ctx.CurrentOffset = os;
            var scanner = new Scanner(ctx, data.Slice((int)os), 0);
            this.CopyRawObjFromSpan(ctx, ref scanner, destination, expectEndObj: false);
        }
        finally
        {
            ctx.CurrentSource = prevSource;
            ctx.CurrentOffset = prevOffset;
        }
    }

    public void Dispose()
    {
        _data = null!;
        Disposed = true;
    }
}
