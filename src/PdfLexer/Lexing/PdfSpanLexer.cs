using PdfLexer.Parsers;
using PdfLexer.Parsers.Structure;

namespace PdfLexer.Lexing;

internal class PdfSpanLexer
{
    /// <summary>
    /// Attempts to tokenize and determine type of the next token / object in the Span.
    /// NOTE: String objects are considered one large token by the lexer.
    /// NOTE: Indirect object references are considered three tokens.
    /// </summary>
    /// <param name="bytes">Data to read.</param>
    /// <param name="type">Type of token found.</param>
    /// <param name="length">Number of bytes in next token.</param>
    /// <returns>Start position of next token, or -1 if unsuccessful.</returns>
    public static int TryReadNextToken(ReadOnlySpan<byte> bytes, out PdfTokenType type, out int length) =>
        TryReadNextToken(bytes, out type, 0, out length);

    public static int TryReadNextToken(ReadOnlySpan<byte> bytes, out PdfTokenType type, int startAt, out int length)
    {
        ReadOnlySpan<byte> buffer = bytes;
        var buffMax = buffer.Length - 1;
        type = PdfTokenType.EOS;

        var i = startAt;

        CommonUtil.SkipWhiteSpace(buffer, ref i);
        if (i > buffMax)
        {
            length = 0;
            return -1;
        }
        byte b = buffer[i];
        while (b == (byte)'%')
        {
            // comments
            var eol = buffer.Slice(i).IndexOfAny((byte)'\r', (byte)'\n');
            if (eol == -1)
            {
                length = -1;
                return -1;
            }
            i += eol;

            CommonUtil.SkipWhiteSpace(buffer, ref i);
            if (i > buffMax)
            {
                length = 0;
                return -1;
            }
            b = buffer[i];
        }

        switch (b)
        {
            case (byte)'t':
                {
                    var current = buffer.Slice(i);
                    if (MatchesKeyword(current, BoolParser.truebytes))
                    {
                        length = 4;
                        type = PdfTokenType.BooleanObj;
                        return i;
                    }

                    if (MatchesKeyword(current, XRefParser.Trailer))
                    {
                        length = 7;
                        type = PdfTokenType.Trailer;
                        return i;
                    }

                    break;
                }
            case (byte)'f':
                if (MatchesKeyword(buffer.Slice(i), BoolParser.falsebytes))
                {
                    length = 5;
                    type = PdfTokenType.BooleanObj;
                    return i;
                }

                break;
            case (byte)'n':
                if (MatchesKeyword(buffer.Slice(i), PdfNull.NullBytes))
                {
                    length = 4;
                    type = PdfTokenType.NullObj;
                    return i;
                }

                break;
            case (byte)'d':
                if (buffer.Length > i + 1 && (buffer[i + 1] == (byte)'0' || buffer[i + 1] == (byte)'1')
                    && (buffer.Length == i + 2 || CommonUtil.IsDelimiterOrWhiteSpace(buffer[i + 2])))
                {
                    length = 2;
                    type = PdfTokenType.Unknown;
                    return i;
                }

                break;
            case (byte)'(':
                {
                    var se = i;
                    if (!StringParser.AdvancePastStringLiteralLong(buffer, ref se))
                    {
                        length = buffer.Length - 1 - se;
                        return -1;
                        // TODO warning to CTX
                        // throw CommonUtil.DisplayDataErrorException(buffer, i, $"String literal end not found.");
                    }
                    type = PdfTokenType.StringStart;
                    length = se - i;
                    return i;
                }

            case (byte)'<':
                {
                    if (buffer.Length > i + 1 && buffer[i + 1] == (byte)'<')
                    {
                        type = PdfTokenType.DictionaryStart;
                        length = 2;
                        return i;
                    }

                    var se = i;
                    if (!StringParser.AdvancePastHexString(buffer, ref se))
                    {
                        length = buffer.Length - 1 - se;
                        return -1;
                        // TODO warning to CTX
                        // throw CommonUtil.DisplayDataErrorException(buffer, i, $"Hex string end not found.");
                    }
                    type = PdfTokenType.StringStart;
                    length = se - i;
                    return i;
                }
            case (byte)'/':
                var ne = i;
                ne++;
                type = PdfTokenType.NameObj;
                NameParser.SkipName(buffer, ref ne);
                length = ne - i;
                return i;
            case (byte)'[':
                type = PdfTokenType.ArrayStart;
                length = 1;
                return i;
            case (byte)'-':
            case (byte)'+':
            case (byte)'.':
            case (byte)'0':
            case (byte)'1':
            case (byte)'2':
            case (byte)'3':
            case (byte)'4':
            case (byte)'5':
            case (byte)'6':
            case (byte)'7':
            case (byte)'8':
            case (byte)'9':
                var nume = i;
                NumberParser.SkipNumber(buffer, ref nume, out bool isDecimal);
                type = isDecimal ? PdfTokenType.DecimalObj : PdfTokenType.NumericObj;
                length = nume - i;
                return i;
            case (byte)'R':
                if (
                    buffer.Length == i + 1 ||
                    (buffer.Length > i + 1 && CommonUtil.IsDelimiterOrWhiteSpace(buffer[i + 1])))
                {
                    type = PdfTokenType.IndirectRef;
                    length = 1;
                    return i;
                }
                break;
            case (byte)'>':
                if (buffer.Length > i + 1 && buffer[i + 1] == (byte)'>')
                {
                    type = PdfTokenType.DictionaryEnd;
                    length = 2;
                    return i;
                }
                type = PdfTokenType.EndString;
                length = 1;
                return i;
            case (byte)']':
                type = PdfTokenType.ArrayEnd;
                length = 1;
                return i;
            case (byte)'e':
                {
                    var current = buffer.Slice(i);
                    if (MatchesEndOfTokenKeyword(current, IndirectSequences.endobj))
                    {
                        type = PdfTokenType.EndObj;
                        length = 6;
                        return i;
                    }

                    if (MatchesKeyword(current, IndirectSequences.endstream))
                    {
                        type = PdfTokenType.EndStream;
                        length = 9;
                        return i;
                    }
                }
                break;
            case (byte)'s':
                if (MatchesStreamKeyword(buffer.Slice(i), IndirectSequences.stream))
                {
                    type = PdfTokenType.StartStream;
                    if (buffer.Length <= i + 6)
                    {
                        // TODO warning to CTX, invalid: Stream not followed by \\r\\n or \\n.
                        length = 6;
                        return i;
                    }


                    var nxt = buffer[i + 6];
                    if (nxt == (byte)'\n')
                    {
                        length = 7;
                        return i;
                    }


                    if (nxt != (byte)'\r')
                    {
                        // TODO warning to CTX, invalid: Stream not followed by \\r\\n or \\n.
                        length = 6;
                        return i;
                    }

                    if (!(buffer.Length > i + 7))
                    {
                        // TODO warning to CTX, invalid: Stream not followed by \\r\\n or \\n.
                        length = 7; // consider \r part of token even though not really valid
                        return i;
                    }

                    nxt = buffer[i + 7];
                    if (nxt != (byte)'\n')
                    {
                        // TODO warning to CTX, invalid: Stream not followed by \\r\\n or \\n.
                        length = 7; // consider \r part of token even though not really valid
                        return i;
                    }

                    length = 8;
                    return i;
                }
                break;
            case (byte)'x':
                if (MatchesKeyword(buffer.Slice(i), XRefParser.xref))
                {
                    length = 4;
                    type = PdfTokenType.Xref;
                    return i;
                }
                break;
            case (byte)'o':
                if (MatchesEndOfTokenKeyword(buffer.Slice(i), IndirectSequences.obj))
                {
                    length = 3;
                    type = PdfTokenType.StartObj;
                    return i;
                }
                break;
            default:
                break;
        }

        // Default tokenization
        var end = i+1;
        CommonUtil.ScanTokenEnd(buffer, ref end);
        length = end - i;
        type = PdfTokenType.Unknown;
        return i;

        static bool MatchesKeyword(ReadOnlySpan<byte> slice, ReadOnlySpan<byte> kw) =>
            slice.StartsWith(kw) && (slice.Length == kw.Length || CommonUtil.IsDelimiterOrWhiteSpace(slice[kw.Length]));

        static bool MatchesEndOfTokenKeyword(ReadOnlySpan<byte> slice, ReadOnlySpan<byte> kw) =>
            slice.StartsWith(kw) && (slice.Length == kw.Length || CommonUtil.IsEndOfToken(slice[kw.Length]));

        static bool MatchesStreamKeyword(ReadOnlySpan<byte> slice, ReadOnlySpan<byte> kw) =>
            slice.StartsWith(kw) && (slice.Length == kw.Length || IsStreamBoundary(slice[kw.Length]));

        static bool IsStreamBoundary(byte next) =>
            CommonUtil.IsDelimiterOrWhiteSpace(next) || next < 0x20 || next > 0x7E;
    }


}
