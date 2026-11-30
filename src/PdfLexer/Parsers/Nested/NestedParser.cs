﻿using PdfLexer.Lexing;

namespace PdfLexer.Parsers.Nested;

internal class NestedParser
{
    private const int MaxPooledStackCapacity = 256;
    private const int MaxPooledBagCapacity = 512;
    private const int MaxBagPoolSize = 8;

    private readonly ParsingContext _ctx;
    private List<ObjParseState>? _cachedStack;
    private List<IPdfObject>? _cachedTopBag;
    private Stack<List<IPdfObject>>? _bagPool;

    public NestedParser(ParsingContext ctx)
    {
        _ctx = ctx;
    }

    private List<ObjParseState> RentStack()
    {
        var s = _cachedStack;
        if (s != null)
        {
            _cachedStack = null;
            return s;
        }
        return new List<ObjParseState>(4);
    }

    private void ReturnStack(List<ObjParseState>? stack)
    {
        if (stack != null && _cachedStack == null && stack.Capacity <= MaxPooledStackCapacity)
        {
            stack.Clear();
            _cachedStack = stack;
        }
    }

    private List<IPdfObject> RentBag()
    {
        var top = _cachedTopBag;
        if (top != null)
        {
            _cachedTopBag = null;
            return top;
        }
        if (_bagPool != null && _bagPool.Count > 0)
        {
            return _bagPool.Pop();
        }
        return new List<IPdfObject>(10);
    }

    private void ReturnBag(List<IPdfObject>? bag)
    {
        if (bag == null || bag.Capacity > MaxPooledBagCapacity)
        {
            return;
        }
        bag.Clear();
        if (_cachedTopBag == null)
        {
            _cachedTopBag = bag;
            return;
        }
        _bagPool ??= new Stack<List<IPdfObject>>(4);
        if (_bagPool.Count < MaxBagPoolSize)
        {
            _bagPool.Push(bag);
        }
    }

    public IPdfObject ParseNestedItem(PdfDocument? doc, ReadOnlySpan<byte> buffer, int startAt, out int itemEnd, Eagerness? eagerness = null)
    {
        ObjParseState currentState = default;
        List<ObjParseState>? stateStack = null;
        var maxDepth = _ctx.Options.MaxNestingDepth > 0 ? _ctx.Options.MaxNestingDepth : NestedUtil.DefaultMaxNestingDepth;

        var eager = eagerness ?? _ctx.Options.Eagerness;
        if (_ctx.CurrentSource == null || (doc?.ForceEager ?? false) || (doc?.IsEncrypted ?? false))
        {
            eager = Eagerness.FullEager;
        }
        bool completed = false;
        var lastStart = startAt;
        itemEnd = 0;
        while ((startAt = PdfSpanLexer.TryReadNextToken(buffer, out var tokenType, lastStart = startAt, out var currentLength)) != -1)
        {
            if (!currentState.IsParsing() && tokenType != PdfTokenType.DictionaryStart && tokenType != PdfTokenType.ArrayStart)
            {
                var info = CommonUtil.GetDataErrorInfo(buffer, startAt);
                _ctx.Error($"Expected dictionary or array start, got {tokenType}: {info}");
                itemEnd = startAt + Math.Max(1, currentLength);
                return PdfNull.Value;
            }

            switch (tokenType)
            {
                case PdfTokenType.NameObj:
                case PdfTokenType.BooleanObj:
                case PdfTokenType.NullObj:
                case PdfTokenType.DecimalObj:
                case PdfTokenType.NumericObj:
                    currentState.Bag.Add(_ctx.GetKnownPdfItem((PdfObjectType)tokenType, buffer, startAt, currentLength, doc, eager));
                    startAt += currentLength;
                    continue;
                case PdfTokenType.StringStart:
                    if (!_ctx.Options.LazyStrings)
                    {
                        currentState.Bag.Add(_ctx.StringParser.Parse(buffer, startAt, currentLength));
                    }
                    else
                    {
                        AddLazyValue(startAt, currentLength, PdfTokenType.StringStart, false);
                    }
                    startAt += currentLength;
                    break;
                case PdfTokenType.DictionaryStart:
                    if (currentState.IsParsing())
                    {
                        switch (eager)
                        {
                            case Eagerness.Lazy:
                                var originalStart = startAt;
                                startAt += currentLength;
                                var end = startAt;
                                if (!NestedUtil.AdvanceToDictEnd(buffer, ref end, out var hadIndirect, maxDepth))
                                {
                                    startAt = end;
                                    goto Done;
                                }

                                AddLazyValue(originalStart, end - originalStart, PdfTokenType.DictionaryStart, hadIndirect);
                                startAt = end;
                                continue;
                            case Eagerness.FullEager:
                            default:
                                if ((stateStack?.Count ?? 0) + 1 >= maxDepth)
                                {
                                    throw new PdfLexerException($"Maximum nesting depth ({maxDepth}) exceeded.");
                                }
                                stateStack ??= RentStack();
                                stateStack.Add(currentState);
                                currentState = default;
                                currentState.State = ParseState.ReadDict;
                                currentState.Bag = RentBag();
                                startAt += currentLength;
                                continue;
                        }
                    }
                    currentState.State = ParseState.ReadDict;
                    currentState.Bag = RentBag();
                    startAt += currentLength;
                    continue;
                case PdfTokenType.ArrayStart:
                    if (currentState.IsParsing())
                    {
                        switch (eager)
                        {
                            case Eagerness.Lazy:
                                var originalStart = startAt;
                                startAt += currentLength;
                                var end = startAt;
                                if (!NestedUtil.AdvanceToArrayEnd(buffer, ref end, out var hadIndirect, maxDepth))
                                {
                                    startAt = end;
                                    goto Done;
                                }

                                AddLazyValue(originalStart, end - originalStart, PdfTokenType.ArrayStart, hadIndirect);
                                startAt = end;
                                continue;
                            case Eagerness.FullEager:
                            default:
                                if ((stateStack?.Count ?? 0) + 1 >= maxDepth)
                                {
                                    throw new PdfLexerException($"Maximum nesting depth ({maxDepth}) exceeded.");
                                }
                                stateStack ??= RentStack();
                                stateStack.Add(currentState);
                                currentState = default;
                                currentState.State = ParseState.ReadArray;
                                currentState.Bag = RentBag();
                                startAt += currentLength;
                                continue;
                        }
                    }
                    currentState.State = ParseState.ReadArray;
                    currentState.Bag = RentBag();
                    startAt += currentLength;
                    continue;
                case PdfTokenType.IndirectRef:
                    currentState.Bag.Add(IndirectRefToken.Value);
                    startAt += 1;
                    continue;
                case PdfTokenType.DictionaryEnd:
                    if (currentState.State != ParseState.ReadDict)
                    {
                        // TODO more advanced repair
                        startAt += currentLength;
                        continue;
                    }
                    {
                        var finishedBag = currentState.Bag;
                        currentState.Dict = currentState.GetDictionaryFromBag(_ctx, doc);
                        currentState.Bag = null!;
                        ReturnBag(finishedBag);
                    }
                    if (stateStack != null && stateStack.Count > 0)
                    {
                        var last = stateStack[^1];
                        last.Bag.Add(currentState.Dict);
                        currentState = last;
                        stateStack.RemoveAt(stateStack.Count - 1);
                        startAt += currentLength;
                        break;
                    }
                    else
                    {
                        itemEnd = startAt + 2;
                        completed = true;
                        goto Done;
                    }
                case PdfTokenType.ArrayEnd:
                    if (currentState.State != ParseState.ReadArray)
                    {
                        // TODO more advanced repair
                        startAt += currentLength;
                        continue;
                    }
                    {
                        var finishedBag = currentState.Bag;
                        currentState.Array = currentState.GetArrayFromBag(doc);
                        currentState.Bag = null!;
                        ReturnBag(finishedBag);
                    }
                    if (stateStack != null && stateStack.Count > 0)
                    {
                        var last = stateStack[^1];
                        last.Bag.Add(currentState.Array);
                        currentState = last;
                        stateStack.RemoveAt(stateStack.Count - 1);
                        startAt += currentLength;
                        break;
                    }
                    else
                    {
                        itemEnd = startAt + 1;
                        completed = true;
                        goto Done;
                    }

                default:
                    var info = CommonUtil.GetDataErrorInfo(buffer, lastStart);
                    _ctx.Error("Unknown token encountered parsing nested item: " + info);
                    if (tokenType == PdfTokenType.StartObj)
                    {
                        // special case.. we known we've over read
                        goto Done;
                    }
                    if (currentLength <= 0)
                    {
                        startAt += 1;
                    }
                    else
                    {
                        startAt += currentLength;
                    }
                    continue;
            }
        }

    Done:

        if (!completed)
        {
            itemEnd = startAt == -1 ? buffer.Length : Math.Min(buffer.Length, Math.Max(startAt, lastStart));
            return AttemptRepairCurrentState(doc, buffer, lastStart, ref currentState, stateStack);
        }

        IPdfObject obj = (IPdfObject)currentState.Dict ?? currentState.Array;
        ReturnStack(stateStack);
        return obj;

        void AddLazyValue(int startPos, int length, PdfTokenType type, bool hadIndirect)
        {
            var lazy = new PdfLazyObject(_ctx.CurrentSource!, _ctx.CurrentOffset + startPos, length, (PdfObjectType)type, _ctx.CurrentReference);
            lazy.HasLazyIndirect = hadIndirect;
            currentState.Bag.Add(lazy);
        }
    }

    private IPdfObject AttemptRepairCurrentState(PdfDocument? doc, ReadOnlySpan<byte> buffer, int lastStart, ref ObjParseState currentState, List<ObjParseState>? stateStack)
    {
        var info = CommonUtil.GetDataErrorInfo(buffer, lastStart);
        _ctx.Error("Parsing ended unexpectedly for looking nested item end: " + info);
        if (!currentState.IsParsing())
        {
            ReturnStack(stateStack);
            return PdfNull.Value;
        }

        var topBag = currentState.Bag;
        if (currentState.State == ParseState.ReadDict)
        {
            currentState.Dict = currentState.GetDictionaryFromBag(_ctx, doc);
        }
        else
        {
            currentState.Array = currentState.GetArrayFromBag(doc);
        }
        currentState.Bag = null!;
        ReturnBag(topBag);

        while (stateStack != null && stateStack.Count > 0)
        {
            var last = stateStack[^1];
            last.Bag.Add(currentState.Array == null ? (IPdfObject)currentState.Dict : (IPdfObject)currentState.Array);
            currentState = last;
            stateStack.RemoveAt(stateStack.Count - 1);

            var bag = currentState.Bag;
            if (currentState.State == ParseState.ReadDict)
            {
                currentState.Dict = currentState.GetDictionaryFromBag(_ctx, doc);
            }
            else
            {
                currentState.Array = currentState.GetArrayFromBag(doc);
            }
            currentState.Bag = null!;
            ReturnBag(bag);
        }
        IPdfObject obj = (IPdfObject)currentState.Dict ?? currentState.Array;
        ReturnStack(stateStack);
        return obj;
    }
}
