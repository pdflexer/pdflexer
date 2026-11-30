using PdfLexer.Parsers;
using PdfLexer.Parsers.Nested;
namespace PdfLexer.Lexing;

internal ref struct Scanner
{
    private ParsingContext Context;
    internal ReadOnlySpan<byte> Data;

    public Scanner(ParsingContext ctx, ReadOnlySpan<byte> data, int startAt = 0, PdfDocument? doc=null)
    {
        Context = ctx;
        Data = data;
        Position = startAt;
        Document = doc;
        CurrentTokenType = PdfTokenType.TBD;
        CurrentLength = 0;
    }

    public PdfTokenType CurrentTokenType;
    public int CurrentLength;
    private PdfDocument? Document; 
    public int Position;

    

    public PdfTokenType Peek()
    {
        if (CurrentTokenType == PdfTokenType.TBD)
        {
            Position = PdfSpanLexer.TryReadNextToken(Data, out CurrentTokenType, Position, out CurrentLength);
        }
        return CurrentTokenType;
    }

    public void SkipCurrent()
    {
        Peek();
        ThrowIfAtEndOfData();
        Position += CurrentLength;
        CurrentTokenType = PdfTokenType.TBD;
    }

    public void SkipExpected(PdfTokenType type)
    {
        Peek();
        ThrowIfAtEndOfData();
        if (type != CurrentTokenType)
        {
            var info = CommonUtil.GetDataErrorInfo(Data, Position);
            throw new PdfLexerTokenMismatchException($"Mismatched token, found {CurrentTokenType}, expected {type}: " + info);
        }
        Position += CurrentLength;
        CurrentTokenType = PdfTokenType.TBD;
    }

    private void ThrowIfAtEndOfData()
    {
        if (Position == -1)
        {
            var pos = Data.Length - 10;
            pos = Math.Max(0, pos);
            throw CommonUtil.DisplayDataErrorException(Data, pos, $"End of data reached");
        }
    }

    public void Advance(int cnt)
    {
        Position += cnt;
        CurrentTokenType = PdfTokenType.TBD;
    }

    public int SkipObject()
    {
        Peek();
        ThrowIfAtEndOfData();
        if ((int)CurrentTokenType > 7)
        {
            throw CommonUtil.DisplayDataErrorException(Data, Position, $"No object found at offset, found token of type {CurrentTokenType.ToString()}");
        }
        var start = Position;
        Position += CurrentLength;
        if (CurrentTokenType == PdfTokenType.ArrayStart)
        {
            if (!NestedUtil.AdvanceToArrayEnd(Data, ref Position, out _, Context.Options.MaxNestingDepth))
            {
                var pos = Data.Length - 10;
                pos = Math.Max(0, pos);
                throw CommonUtil.DisplayDataErrorException(Data, pos, $"Unable to find array end");
            }
        }
        else if (CurrentTokenType == PdfTokenType.DictionaryStart)
        {
            if (!NestedUtil.AdvanceToDictEnd(Data, ref Position, out _, Context.Options.MaxNestingDepth))
            {
                var pos = Data.Length - 10;
                pos = Math.Max(0, pos);
                throw CommonUtil.DisplayDataErrorException(Data, pos, $"Unable to find dictionary end");
            }
        }
        CurrentTokenType = PdfTokenType.TBD;
        return Position - start;
    }

    public void ScanToToken(ReadOnlySpan<byte> token)
    {
        var loc = Data.Slice(Position).IndexOf(token);
        if (loc == -1)
        {
            CurrentTokenType = PdfTokenType.EOS;
        }
        else
        {
            Position = Position+loc;
            CurrentTokenType = PdfTokenType.TBD;
        }
    }

    public ReadOnlySpan<byte> GetCurrentData()
    {
        Peek();
        ThrowIfAtEndOfData();
        return Data.Slice(Position, CurrentLength);
    }

    public IPdfObject GetCurrentObject()
    {
        Peek();
        ThrowIfAtEndOfData();
        if ((int)CurrentTokenType > 7)
        {
            throw CommonUtil.DisplayDataErrorException(Data, Position, $"No object found at offset, found token of type {CurrentTokenType.ToString()}");
        }
        switch (CurrentTokenType)
        {
            case PdfTokenType.DictionaryStart:
            case PdfTokenType.ArrayStart:
                {
                    var obj = Context.NestedParser.ParseNestedItem(Document, Data, Position, out var end);
                    Position = end;
                    CurrentTokenType = PdfTokenType.TBD;
                    return obj;
                }
            default:
                {
                    var obj = Context.GetKnownPdfItem((PdfObjectType)CurrentTokenType, Data, Position, CurrentLength, Document);
                    Position += CurrentLength;
                    CurrentTokenType = PdfTokenType.TBD;
                    return obj;
                }
        }
    }

    public bool TryFindEndStream(int minPosition = 0)
    {
        if (Position < minPosition)
        {
            Position = minPosition;
        }
        var pos = Data.Slice(Position).IndexOf(IndirectSequences.endstream);
        if (pos != -1)
        {
            Position += pos;
            StripPrecedingEol(Data, minPosition, ref Position);
            return true;
        }

        var original = Position;
        Position = minPosition;
        pos = 0;
        var lastPos = -1;

        while (Position < original && (pos = Data.Slice(Position).IndexOf(IndirectSequences.endstream)) != -1)
        {
            var foundAt = Position + pos;
            if (foundAt >= original)
            {
                break;
            }
            lastPos = foundAt;
            Position = foundAt + 1;
        }

        if (lastPos < minPosition)
        {
            Position = original;
            return false;
        }

        Position = lastPos;
        StripPrecedingEol(Data, minPosition, ref Position);
        return true;

        static void StripPrecedingEol(ReadOnlySpan<byte> data, int floor, ref int position)
        {
            if (position > floor && data[position - 1] == (byte)'\n')
            {
                position--;
                if (position > floor && data[position - 1] == (byte)'\r')
                {
                    position--;
                }
            }
            else if (position > floor && data[position - 1] == (byte)'\r')
            {
                position--;
            }
        }
    }

    public bool TryScanBackTokens(int count, int maxScan)
    {
        CurrentTokenType = PdfTokenType.TBD;
        count += 1;
        var total = 0;
        var cnt = 0;
        var isWhite = false;
        while (total < maxScan && Position > 0)
        {
            Position--;
            total++;
            var b = Data[Position];
            if (!CommonUtil.IsNonBinary(b))
            {
                break;
            }
            if (CommonUtil.IsWhiteSpace(b))
            {
                if (!isWhite)
                {
                    cnt++;
                }
                isWhite = true;
            }
            else
            {
                isWhite = false;
            }

            if (cnt >= count)
            {
                return true;
            }
        }
        return false;
    }
}
