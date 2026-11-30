﻿using PdfLexer.Lexing;
using PdfLexer.Parsers.Structure;
using PdfLexer.Serializers;
using System.Buffers;
using System.Diagnostics;

namespace PdfLexer.IO;


/// <summary>
/// Wrapper for pdf 1.5 object streams based on streams
/// </summary>
internal class ObjectStreamFileDataSource : StreamBase
{
    private readonly List<int> _offsets;
    private readonly int _start;
    private readonly int SourceObject;

    public override bool IsEncrypted => false;

    public ObjectStreamFileDataSource(PdfDocument doc, int sourceObject, Stream data, List<int> oss, int start) : base(doc, data, false)
    {
        SourceObject = sourceObject;
        _offsets = oss;
        _start = start;
    }

    public override IPdfObject GetIndirectObject(ParsingContext ctx, XRefEntry xref)
    {
        Debug.Assert(xref.ObjectStreamNumber == SourceObject);
        var prevSource = ctx.CurrentSource;
        var prevOffset = ctx.CurrentOffset;
        byte[]? data = null;
        try
        {
            data = GetRented(ctx, xref, out var validLength, out _);
            if (data == null)
            {
                return PdfNull.Value;
            }
            ReadOnlySpan<byte> span = data.AsSpan(0, validLength);
            return ctx.GetPdfItem(span, 0, out _, Document, Eagerness.FullEager);
        }
        finally
        {
            if (data != null)
            {
                ArrayPool<byte>.Shared.Return(data);
            }
            ctx.CurrentSource = prevSource;
            ctx.CurrentOffset = prevOffset;
        }
    }

    public override void CopyIndirectObject(ParsingContext ctx, XRefEntry xref, WritingContext destination)
    {
        var prevSource = ctx.CurrentSource;
        var prevOffset = ctx.CurrentOffset;
        byte[]? data = null;
        try
        {
            data = GetRented(ctx, xref, out var validLength, out _);
            if (data == null)
            {
                destination.SerializeObject(PdfNull.Value);
                return;
            }
            var scanner = new Scanner(ctx, data.AsSpan(0, validLength), 0);
            this.CopyRawObjFromSpan(ctx, ref scanner, destination, expectEndObj: false);
        }
        finally
        {
            if (data != null)
            {
                ArrayPool<byte>.Shared.Return(data);
            }
            ctx.CurrentSource = prevSource;
            ctx.CurrentOffset = prevOffset;
        }
    }

    private byte[]? GetRented(ParsingContext ctx, XRefEntry xref, out int validLength, out long os)
    {
        validLength = 0;
        os = 0;
        if (xref.ObjectIndex < 0 || xref.ObjectIndex >= _offsets.Count)
        {
            ctx.Error($"XRef stream entry {xref} index {xref.ObjectIndex} out of range (count {_offsets.Count})");
            return null;
        }

        int rawOffset = _offsets[xref.ObjectIndex];
        if (rawOffset < 0)
        {
            ctx.Error($"XRef stream entry {xref} has invalid offset {rawOffset}");
            return null;
        }

        os = (long)rawOffset + _start;
        if (os < _start || os >= _stream.Length)
        {
            ctx.Error($"XRef stream entry {xref} offset {os} out of range (length {_stream.Length})");
            return null;
        }

        long end = _stream.Length;
        if (_offsets.Count > xref.ObjectIndex + 1)
        {
            int nextRaw = _offsets[xref.ObjectIndex + 1];
            long nextOs = nextRaw >= 0 ? (long)nextRaw + _start : -1;
            if (nextOs > os && nextOs <= _stream.Length)
            {
                end = nextOs;
            }
            else if (nextOs <= os)
            {
                for (int k = 0; k < _offsets.Count; k++)
                {
                    if (_offsets[k] < 0) { continue; }
                    long candidate = (long)_offsets[k] + _start;
                    if (candidate > os && candidate < end)
                    {
                        end = candidate;
                    }
                }
            }
        }

        long rawLen = end - os;
        if (rawLen <= 0 || rawLen > int.MaxValue)
        {
            ctx.Error($"XRef stream entry {xref} computed invalid length {rawLen}");
            return null;
        }

        int length = (int)rawLen;
        ctx.CurrentSource = this;
        ctx.CurrentOffset = os;
        var buffer = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            _stream.Seek(os, SeekOrigin.Begin);
            int total = 0;
            int read;
            while (total < length && (read = _stream.Read(buffer, total, length - total)) > 0)
            {
                total += read;
            }
            validLength = total;
            return buffer;
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(buffer);
            throw;
        }
    }
}
