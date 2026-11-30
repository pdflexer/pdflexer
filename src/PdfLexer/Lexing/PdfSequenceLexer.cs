using System.Buffers;
using PdfLexer.Parsers;
using PdfLexer.Parsers.Structure;

namespace PdfLexer.Lexing;

internal static class PdfSequenceLexer
{
    private static List<KeyValuePair<PdfTokenType, byte[]>> sTokens = new List<KeyValuePair<PdfTokenType, byte[]>>
    {
        new KeyValuePair<PdfTokenType, byte[]> (PdfTokenType.StartStream, IndirectSequences.stream),
        new KeyValuePair<PdfTokenType, byte[]> (PdfTokenType.StartXref, IndirectSequences.strartxref)
    };

    private static byte[] eolChars = new byte[] { (byte)'\r', (byte)'\n' };
    /// <summary>
    /// Attempts to tokenize and determine type of the next token / object from the reader.
    /// NOTE: String objects are considered one large token by the lexer.
    /// NOTE: Indirect object references are considered three tokens.
    /// </summary>
    /// <param name="reader">SequenceReader to read.</param>
    /// <param name="isCompleted">Signifies if the underlying ReadOnlySequence has read all available data.</param>
    /// <param name="type">Type of token found.</param>
    /// <param name="start">SequencePosition of token start.</param>
    /// <returns>If token was successfully lexed.</returns>
    public static bool TryReadNextToken(this ref SequenceReader<byte> reader, bool isCompleted, out PdfTokenType type, out long start)
    {
        reader.AdvancePastAny(CommonUtil.WhiteSpaces);

        type = PdfTokenType.TBD;
        if (!reader.TryPeek(out byte b))
        {
            start = reader.Consumed;
            return false;
        }

        // TODO support reading comments
        while (b == (byte)'%')
        {
            // comments
            if (!reader.TryAdvanceToAny(eolChars, true))
            {
                start = reader.Consumed;
                return false;
            }
            reader.AdvancePastAny(CommonUtil.WhiteSpaces);

            if (!reader.TryPeek(out b))
            {
                start = reader.Consumed;
                return false;
            }
        }

        start = reader.Consumed;

        switch (b)
        {
            case (byte)'t':
                {
                    var m1 = TryMatchKeyword(ref reader, BoolParser.truebytes, isCompleted);
                    if (m1 == KeywordMatch.Matched)
                    {
                        type = PdfTokenType.BooleanObj;
                        return true;
                    }
                    var m2 = TryMatchKeyword(ref reader, XRefParser.Trailer, isCompleted);
                    if (m2 == KeywordMatch.Matched)
                    {
                        type = PdfTokenType.Trailer;
                        return true;
                    }
                    if (m1 == KeywordMatch.NeedMoreData || m2 == KeywordMatch.NeedMoreData)
                    {
                        return false;
                    }
                    break;
                }
            case (byte)'f':
                {
                    var m = TryMatchKeyword(ref reader, BoolParser.falsebytes, isCompleted);
                    if (m == KeywordMatch.Matched)
                    {
                        type = PdfTokenType.BooleanObj;
                        return true;
                    }
                    if (m == KeywordMatch.NeedMoreData) { return false; }
                    break;
                }
            case (byte)'n':
                {
                    var m = TryMatchKeyword(ref reader, PdfNull.NullBytes, isCompleted);
                    if (m == KeywordMatch.Matched)
                    {
                        type = PdfTokenType.NullObj;
                        return true;
                    }
                    if (m == KeywordMatch.NeedMoreData) { return false; }
                    break;
                }
            case (byte)'d':
                {
                    if (reader.Remaining < 2)
                    {
                        if (!isCompleted) { return false; }
                        break;
                    }
                    reader.Advance(1);
                    reader.TryPeek(out byte d2);
                    if (d2 == (byte)'0' || d2 == (byte)'1')
                    {
                        if (reader.Remaining < 2 && !isCompleted)
                        {
                            reader.Rewind(1);
                            return false;
                        }
                        reader.Advance(1);
                        if (!reader.TryPeek(out byte d3) || CommonUtil.IsDelimiterOrWhiteSpace(d3))
                        {
                            type = PdfTokenType.Unknown;
                            return true;
                        }
                        reader.Rewind(2);
                        break;
                    }
                    reader.Rewind(1);
                    break;
                }
            case (byte)'(':
                type = PdfTokenType.StringStart;
                return StringParser.TryAdvancePastString(ref reader);
            case (byte)'<':
                if (reader.Remaining < 2 && !isCompleted)
                {
                    return false;
                }
                if (reader.Remaining >= 2 && reader.IsNext(PdfDictionary.start, true))
                {
                    type = PdfTokenType.DictionaryStart;
                    return true;
                }

                type = PdfTokenType.StringStart;
                return StringParser.TryAdvancePastString(ref reader);
            case (byte)'/':
                reader.TryRead(out _);
                type = PdfTokenType.NameObj;
                if (!reader.TryAdvanceToAny(NameParser.NameTerminators, false))
                {
                    if (isCompleted)
                    {
                        reader.Advance(reader.Remaining);
                        return true;
                    }
                    reader.Rewind(1);
                    return false;
                }
                return true;
            case (byte)'[':
                {
                    type = PdfTokenType.ArrayStart;
                    reader.Advance(1);
                    return true;
                }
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
                type = PdfTokenType.NumericObj;
                reader.AdvancePastAny(CommonUtil.ints);
                if (reader.End && isCompleted)
                {
                    return true;
                }
                else if (reader.End)
                {
                    return false;
                }
                if (!reader.TryPeek(out var dg))
                {
                    return false;
                }
                if (dg != (byte)'.')
                {
                    return true;
                }
                reader.Advance(1);
                type = PdfTokenType.DecimalObj;
                reader.AdvancePastAny(CommonUtil.ints);
                if (reader.End && isCompleted)
                {
                    return true;
                }
                else if (reader.End)
                {
                    return false;
                }

                return true;
            case (byte)'R':
                {
                    if (reader.Remaining < 2 && !isCompleted)
                    {
                        return false;
                    }
                    reader.Advance(1);
                    if (!reader.TryPeek(out byte nextR) || CommonUtil.IsDelimiterOrWhiteSpace(nextR))
                    {
                        type = PdfTokenType.IndirectRef;
                        return true;
                    }
                    reader.Rewind(1);
                    break;
                }
            case (byte)'>':
                if (reader.Remaining < 2 && !isCompleted)
                {
                    return false;
                }
                if (reader.Remaining >= 2 && reader.IsNext(PdfDictionary.end, true))
                {
                    type = PdfTokenType.DictionaryEnd;
                    return true;
                }
                reader.Advance(1);
                type = PdfTokenType.EndString;
                return true;
            case (byte)']':
                reader.TryRead(out _);
                type = PdfTokenType.ArrayEnd;
                return true;
            case (byte)'s':
                {
                    var ms = TryMatchKeyword(ref reader, IndirectSequences.stream, isCompleted, boundary: BoundaryKind.StreamBoundary);
                    if (ms == KeywordMatch.Matched)
                    {
                        type = PdfTokenType.StartStream;
                        if (!reader.TryRead(out var nxt))
                        {
                            if (!isCompleted)
                            {
                                reader.Rewind(6);
                                return false;
                            }
                            return true;
                        }
                        if (nxt == (byte)'\n')
                        {
                            return true;
                        }

                        if (nxt != (byte)'\r')
                        {
                            // todo warning
                            reader.Rewind(1);
                            return true;
                        }

                        if (!reader.TryRead(out nxt))
                        {
                            if (!isCompleted)
                            {
                                reader.Rewind(7);
                                return false;
                            }
                            return true;
                        }

                        if (nxt != (byte)'\n')
                        {
                            reader.Rewind(1);
                            return true;
                        }

                        return true;
                    }

                    var mx = TryMatchKeyword(ref reader, IndirectSequences.strartxref, isCompleted);
                    if (mx == KeywordMatch.Matched)
                    {
                        type = PdfTokenType.StartXref;
                        return true;
                    }
                    if (ms == KeywordMatch.NeedMoreData || mx == KeywordMatch.NeedMoreData) { return false; }
                    break;
                }
            case (byte)'e':
                {
                    var m1 = TryMatchKeyword(ref reader, IndirectSequences.endobj, isCompleted, allowExactAtIncompleteEnd: true, boundary: BoundaryKind.EndOfToken);
                    if (m1 == KeywordMatch.Matched)
                    {
                        type = PdfTokenType.EndObj;
                        return true;
                    }

                    var m2 = TryMatchKeyword(ref reader, IndirectSequences.endstream, isCompleted);
                    if (m2 == KeywordMatch.Matched)
                    {
                        type = PdfTokenType.EndStream;
                        return true;
                    }
                    if (m1 == KeywordMatch.NeedMoreData || m2 == KeywordMatch.NeedMoreData) { return false; }
                    break;
                }
            case (byte)'x':
                {
                    var m = TryMatchKeyword(ref reader, XRefParser.xref, isCompleted);
                    if (m == KeywordMatch.Matched)
                    {
                        type = PdfTokenType.Xref;
                        return true;
                    }
                    if (m == KeywordMatch.NeedMoreData) { return false; }
                    break;
                }
            case (byte)'o':
                {
                    var m = TryMatchKeyword(ref reader, IndirectSequences.obj, isCompleted, boundary: BoundaryKind.EndOfToken);
                    if (m == KeywordMatch.Matched)
                    {
                        type = PdfTokenType.StartObj;
                        return true;
                    }
                    if (m == KeywordMatch.NeedMoreData) { return false; }
                    break;
                }
        }

        if (!reader.TryAdvanceToAny(CommonUtil.Terminators, false))
        {
            if (!isCompleted) { return false; }
            reader.Advance(reader.Remaining);
        }
        type = PdfTokenType.Unknown;
        return true;

        static KeywordMatch TryMatchKeyword(ref SequenceReader<byte> rdr, ReadOnlySpan<byte> kw, bool isCompleted, bool allowExactAtIncompleteEnd = false, BoundaryKind boundary = BoundaryKind.DelimiterOrWs)
        {
            long minNeeded = (isCompleted || allowExactAtIncompleteEnd) ? kw.Length : kw.Length + 1;
            if (rdr.Remaining < minNeeded)
            {
                if (!isCompleted && rdr.Remaining > 0)
                {
                    int checkLen = (int)Math.Min(rdr.Remaining, kw.Length);
                    if (!rdr.IsNext(kw.Slice(0, checkLen), false))
                    {
                        return KeywordMatch.NoMatch;
                    }
                }
                return isCompleted ? KeywordMatch.NoMatch : KeywordMatch.NeedMoreData;
            }
            if (!rdr.IsNext(kw, advancePast: true))
            {
                return KeywordMatch.NoMatch;
            }
            if (!rdr.TryPeek(out byte next))
            {
                return KeywordMatch.Matched;
            }
            bool ok = boundary switch
            {
                BoundaryKind.EndOfToken => CommonUtil.IsEndOfToken(next),
                BoundaryKind.StreamBoundary => CommonUtil.IsDelimiterOrWhiteSpace(next) || next < 0x20 || next > 0x7E,
                _ => CommonUtil.IsDelimiterOrWhiteSpace(next),
            };
            if (!ok)
            {
                rdr.Rewind(kw.Length);
                return KeywordMatch.NoMatch;
            }
            return KeywordMatch.Matched;
        }
    }

    private enum BoundaryKind
    {
        DelimiterOrWs,
        EndOfToken,
        StreamBoundary
    }

    private enum KeywordMatch
    {
        NoMatch,
        Matched,
        NeedMoreData
    }
    internal static bool ReadRequiredByte(this ref SequenceReader<byte> reader, bool isCompleted, out byte value)
    {
        if (!reader.TryRead(out value))
        {
            if (isCompleted)
            {
                throw CommonUtil.DisplayDataErrorException(ref reader, "Unknown / invalid token");
            }

            return false;
        }

        return true;
    }

}
