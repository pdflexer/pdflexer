﻿using System.Buffers;

namespace PdfLexer.Parsers;

internal class DictionaryParser : Parser<PdfDictionary>
{
    private readonly ParsingContext _ctx;

    public DictionaryParser(ParsingContext ctx)
    {
        _ctx = ctx;
    }

    public override PdfDictionary Parse(ReadOnlySpan<byte> buffer) => Parse(buffer, 0, buffer.Length);

    public override PdfDictionary Parse(ReadOnlySpan<byte> buffer, int start, int length)
        => Parse(buffer, start, length, null);

    public PdfDictionary Parse(ReadOnlySpan<byte> buffer, int start, int length, Eagerness? eagerness)
    {
        var dict = _ctx.NestedParser.ParseNestedItem(_ctx.CurrentSource?.Document, buffer, start, out _, eagerness) as PdfDictionary;
        return dict!;
    }

    public PdfDictionary Parse(in ReadOnlySequence<byte> sequence, Eagerness? eagerness)
    {
        if (sequence.IsSingleSegment)
        {
            return Parse(sequence.FirstSpan, 0, sequence.FirstSpan.Length, eagerness);
        }

        var len = (int)sequence.Length;
        var buffer = ArrayPool<byte>.Shared.Rent(len);
        try
        {
            sequence.CopyTo(buffer);
            Span<byte> buff = buffer;
            return Parse(buff.Slice(0, len), 0, len, eagerness);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
