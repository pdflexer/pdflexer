using PdfLexer.Lexing;
using PdfLexer.Operators;

namespace PdfLexer.Content;

internal static class InlineImageHelper
{
    private static readonly byte[] EI = new byte[] { (byte)'E', (byte)'I' };

    /// <summary>
    /// Finds the byte index of the 'E' in the closing 'EI' operator for an inline image.
    /// Returns -1 if no closing 'EI' can be found.
    /// </summary>
    internal static int FindEndOfImage(ParsingContext ctx, ReadOnlySpan<byte> data, int afterID)
    {
        if (afterID >= data.Length)
        {
            return -1;
        }

        // Fast deterministic path for JPEG (DCTDecode) inline images:
        // only accepted if 'EI' appears immediately after EOI (FF D9) + optional whitespace.
        int dataStart = SkipSingleLeadingWhitespace(data, afterID);
        int jpegEnd = TryFindJpegEnd(data, dataStart);
        if (jpegEnd != -1)
        {
            int pos = SkipInlineWhitespace(data, jpegEnd);
            if (pos + 2 <= data.Length
                && data[pos] == (byte)'E'
                && data[pos + 1] == (byte)'I'
                && IsValidEndAfterEI(data, pos + 2))
            {
                return pos;
            }
        }

        int found = FindEI(data, afterID, requireStartBreak: true, requireKnownOp: true);
        if (found != -1) { return found; }

        ctx.Error("End of image not found with strict rules, trying with relaxed rules.");

        found = FindEI(data, afterID, requireStartBreak: false, requireKnownOp: true);
        if (found != -1) { return found; }

        found = FindEI(data, afterID, requireStartBreak: false, requireKnownOp: false);
        if (found != -1) { return found; }

        found = FindLastEI(data, afterID);
        if (found != -1) { return found; }

        ctx.Error("End of image not found, assuming rest of content is data.");
        return -1;
    }

    private static int SkipSingleLeadingWhitespace(ReadOnlySpan<byte> data, int afterID)
    {
        if (afterID + 1 < data.Length && data[afterID] == (byte)'\r' && data[afterID + 1] == (byte)'\n')
        {
            return afterID + 2;
        }
        if (afterID < data.Length && CommonUtil.IsWhiteSpace(data[afterID]))
        {
            return afterID + 1;
        }
        return afterID;
    }

    private static int SkipInlineWhitespace(ReadOnlySpan<byte> data, int pos)
    {
        while (pos < data.Length && CommonUtil.IsWhiteSpace(data[pos]))
        {
            pos++;
        }
        return pos;
    }

    /// <summary>
    /// Walks JPEG marker segments from SOI (FF D8 FF) to EOI (FF D9).
    /// Returns the index immediately after FF D9, or -1 if the stream is not a well-formed JPEG.
    /// </summary>
    internal static int TryFindJpegEnd(ReadOnlySpan<byte> data, int startPos)
    {
        if (startPos < 0 || startPos + 3 > data.Length)
        {
            return -1;
        }
        if (data[startPos] != 0xFF || data[startPos + 1] != 0xD8 || data[startPos + 2] != 0xFF)
        {
            return -1;
        }

        int pos = startPos + 2;
        while (pos < data.Length)
        {
            if (data[pos] != 0xFF)
            {
                return -1;
            }
            while (pos < data.Length && data[pos] == 0xFF)
            {
                pos++;
            }
            if (pos >= data.Length)
            {
                return -1;
            }

            byte marker = data[pos++];
            if (marker == 0xD9) // EOI
            {
                return pos;
            }
            if (marker == 0x00)
            {
                return -1;
            }
            if (marker == 0x01 || marker == 0xD8 || (marker >= 0xD0 && marker <= 0xD7))
            {
                continue;
            }

            if (pos + 2 > data.Length)
            {
                return -1;
            }
            int segLen = (data[pos] << 8) | data[pos + 1];
            if (segLen < 2 || pos + segLen > data.Length)
            {
                return -1;
            }
            pos += segLen;

            if (marker == 0xDA) // SOS: scan entropy-coded data until next non-stuffed/non-RST marker
            {
                while (pos < data.Length)
                {
                    int rel = data.Slice(pos).IndexOf((byte)0xFF);
                    if (rel == -1)
                    {
                        return -1;
                    }
                    pos += rel;
                    int ffEnd = pos;
                    while (ffEnd < data.Length && data[ffEnd] == 0xFF)
                    {
                        ffEnd++;
                    }
                    if (ffEnd >= data.Length)
                    {
                        return -1;
                    }
                    byte next = data[ffEnd];
                    if (next == 0x00 || (next >= 0xD0 && next <= 0xD7))
                    {
                        pos = ffEnd + 1;
                    }
                    else
                    {
                        pos = ffEnd - 1;
                        break;
                    }
                }
            }
        }

        return -1;
    }

    private static int FindEI(ReadOnlySpan<byte> data, int startPos, bool requireStartBreak, bool requireKnownOp)
    {
        int current = startPos;
        while (current < data.Length)
        {
            int rel = data.Slice(current).IndexOf(EI);
            if (rel == -1)
            {
                return -1;
            }
            int i = current + rel;

            if ((!requireStartBreak || i == 0 || CommonUtil.IsWhiteSpace(data[i - 1]))
                && IsValidEndAfterEI(data, i + 2)
                && IsLikelyContentStream(data, i + 2, requireKnownOp))
            {
                return i;
            }

            current = i + 2;
        }

        return -1;
    }

    private static int FindLastEI(ReadOnlySpan<byte> data, int startPos)
    {
        int end = data.Length;
        while (end > startPos)
        {
            int rel = data.Slice(startPos, end - startPos).LastIndexOf(EI);
            if (rel == -1)
            {
                return -1;
            }
            int i = startPos + rel;
            if (IsValidEndAfterEI(data, i + 2))
            {
                return i;
            }
            end = i;
        }

        return -1;
    }

    private static bool IsValidEndAfterEI(ReadOnlySpan<byte> data, int afterEiPos)
    {
        if (afterEiPos >= data.Length)
        {
            return true;
        }
        byte next = data[afterEiPos];
        return CommonUtil.IsWhiteSpace(next)
            || next == (byte)'/'
            || next == (byte)'('
            || next == (byte)'<'
            || next == (byte)'['
            || next == (byte)'%';
    }

    private static bool IsLikelyContentStream(ReadOnlySpan<byte> data, int startPos, bool requireKnownOp)
    {
        int pos = startPos;
        int validOps = 0;
        const int MaxTokens = 64;

        for (int tokens = 0; tokens < MaxTokens; tokens++)
        {
            if (!SkipValidWhitespaceAndComments(data, ref pos))
            {
                return false;
            }
            if (pos >= data.Length)
            {
                return true;
            }

            int tokStart = PdfSpanLexer.TryReadNextToken(data, out var tokType, pos, out var tokLen);
            if (tokStart == -1 || tokLen <= 0)
            {
                return false;
            }

            int tokEnd = tokStart + tokLen;
            switch (tokType)
            {
                case PdfTokenType.Unknown:
                    if (!IsPrintableAsciiToken(data.Slice(tokStart, tokLen)))
                    {
                        return false;
                    }
                    if (requireKnownOp)
                    {
                        if (tokLen > 3)
                        {
                            return false;
                        }
                        var op = PdfOperator.GetType(data, tokStart, tokLen);
                        if (!IsKnownContentOperator((int)op))
                        {
                            return false;
                        }
                        if (op == PdfOperatorType.BI || op == PdfOperatorType.BX)
                        {
                            return true;
                        }
                        if (++validOps >= 2)
                        {
                            return true;
                        }
                    }
                    else
                    {
                        if (tokLen == 2 && data[tokStart] == (byte)'B' && (data[tokStart + 1] == (byte)'I' || data[tokStart + 1] == (byte)'X'))
                        {
                            return true;
                        }
                        if (++validOps >= 2 && tokEnd - startPos >= 16)
                        {
                            return true;
                        }
                    }
                    break;

                case PdfTokenType.StringStart:
                    if (data[tokStart] == (byte)'<'
                        && (tokLen < 2 || data[tokEnd - 1] != (byte)'>' || !IsValidHexString(data.Slice(tokStart + 1, tokLen - 2))))
                    {
                        return false;
                    }
                    break;

                case PdfTokenType.NameObj:
                    if (HasControlChars(data.Slice(tokStart, tokLen)))
                    {
                        return false;
                    }
                    break;

                case PdfTokenType.NumericObj:
                case PdfTokenType.DecimalObj:
                case PdfTokenType.ArrayStart:
                case PdfTokenType.ArrayEnd:
                case PdfTokenType.DictionaryStart:
                case PdfTokenType.DictionaryEnd:
                case PdfTokenType.BooleanObj:
                case PdfTokenType.NullObj:
                    break;

                default:
                    return false;
            }

            pos = tokEnd;
        }

        return true;
    }

    private static bool SkipValidWhitespaceAndComments(ReadOnlySpan<byte> data, ref int pos)
    {
        while (pos < data.Length)
        {
            byte b = data[pos];
            if (CommonUtil.IsWhiteSpace(b))
            {
                pos++;
                continue;
            }
            if (b == (byte)'%')
            {
                int eol = data.Slice(pos).IndexOfAny((byte)'\r', (byte)'\n');
                var comment = eol == -1 ? data.Slice(pos + 1) : data.Slice(pos + 1, eol - 1);
                for (int i = 0; i < comment.Length; i++)
                {
                    byte cb = comment[i];
                    if ((cb < 0x20 && cb != (byte)'\t') || cb == 0x7F)
                    {
                        return false;
                    }
                }
                if (eol == -1)
                {
                    if (comment.IndexOf(EI) != -1)
                    {
                        return false;
                    }
                    pos = data.Length;
                    return true;
                }
                pos += eol;
                continue;
            }
            return b >= 0x20 && b < 0x7F;
        }
        return true;
    }

    private static bool IsPrintableAsciiToken(ReadOnlySpan<byte> token)
    {
        for (int i = 0; i < token.Length; i++)
        {
            byte b = token[i];
            if (b < 0x21 || b >= 0x7F)
            {
                return false;
            }
        }
        return true;
    }

    private static bool HasControlChars(ReadOnlySpan<byte> token)
    {
        for (int i = 0; i < token.Length; i++)
        {
            byte b = token[i];
            if (b < 0x21 || b == 0x7F)
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsValidHexString(ReadOnlySpan<byte> inner)
    {
        for (int i = 0; i < inner.Length; i++)
        {
            byte b = inner[i];
            bool ok = (b >= (byte)'0' && b <= (byte)'9')
                || (b >= (byte)'a' && b <= (byte)'f')
                || (b >= (byte)'A' && b <= (byte)'F')
                || CommonUtil.IsWhiteSpace(b);
            if (!ok)
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsKnownContentOperator(int oi)
    {
        if (oi <= 0 || oi == (int)PdfOperatorType.EI || oi == (int)PdfOperatorType.ID)
        {
            return false;
        }
        return oi < 256
            ? ParseOpMapping<double>.SingleByteParsers[oi] != null
            : ParseOpMapping<double>.Parsers.ContainsKey(oi);
    }
}
