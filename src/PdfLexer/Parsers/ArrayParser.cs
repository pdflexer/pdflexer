﻿using System.Buffers;

namespace PdfLexer.Parsers;

internal class ArrayParser : Parser<PdfArray>
{
    private readonly ParsingContext _ctx;

    public ArrayParser(ParsingContext ctx)
    {
        _ctx = ctx;
    }

    public override PdfArray Parse(ReadOnlySpan<byte> buffer) => Parse(buffer, null);

    public PdfArray Parse(ReadOnlySpan<byte> buffer, Eagerness? eagerness)
    {
        var obj = _ctx.NestedParser.ParseNestedItem(_ctx.CurrentSource?.Document, buffer, 0, out _, eagerness) as PdfArray;
        return obj!;
    }

    public PdfArray Parse(in ReadOnlySequence<byte> sequence, Eagerness? eagerness)
    {
        if (sequence.IsSingleSegment)
        {
            return Parse(sequence.FirstSpan, eagerness);
        }

        var len = (int)sequence.Length;
        var buffer = ArrayPool<byte>.Shared.Rent(len);
        try
        {
            sequence.CopyTo(buffer);
            Span<byte> buff = buffer;
            return Parse(buff.Slice(0, len), eagerness);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
