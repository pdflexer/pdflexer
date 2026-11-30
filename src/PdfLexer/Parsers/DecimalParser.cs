using System.Buffers.Text;
using System.Diagnostics;
using System.Text;

namespace PdfLexer.Parsers;

internal class DecimalParser : Parser<PdfNumber>
{
    private static readonly PdfDecimalNumber Zero = new PdfDecimalNumber(0);
    private readonly ParsingContext? _ctx;

    public DecimalParser(ParsingContext? ctx = null)
    {
        _ctx = ctx;
    }

    public override PdfNumber Parse(ReadOnlySpan<byte> buffer)
    {
        if (buffer.IsEmpty) { return Zero; }
        if (buffer[0] == (byte)'+')
        {
            if (buffer.Length == 1) { return Zero; }
            buffer = buffer.Slice(1);
        }
        if (buffer.Length == 1)
        {
            switch (buffer[0])
            {
                case (byte)'-':
                case (byte)'0':
                case (byte)'.':
                    return Zero;
            }
        }
        if (buffer.Length == 2 && buffer[0] == (byte)'-' && buffer[1] == (byte)'.')
        {
            return Zero;
        }
        return GetNumber(buffer);
    }

    private PdfNumber GetNumber(ReadOnlySpan<byte> buffer)
    {
        if (Utf8Parser.TryParse(buffer, out decimal val, out int consumed) && consumed == buffer.Length)
        {
            return new PdfDecimalNumber(val);
        }
        if (Utf8Parser.TryParse(buffer, out double dval, out int dconsumed) && dconsumed == buffer.Length)
        {
            return new PdfDoubleNumber(dval);
        }
        _ctx?.Error("Bad data for decimal number: " + Encoding.ASCII.GetString(buffer));
        if (consumed > 0)
        {
            return new PdfDecimalNumber(val);
        }
        if (dconsumed > 0)
        {
            return new PdfDoubleNumber(dval);
        }
        return Zero;
    }
}
