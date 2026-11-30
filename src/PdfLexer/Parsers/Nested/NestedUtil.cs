using System.Buffers;

namespace PdfLexer.Parsers.Nested;

internal static class NestedUtil
{
    internal const int DefaultMaxNestingDepth = 128;

    private static readonly SearchValues<byte> DictScanTerms = SearchValues.Create("<>(R%"u8);
    private static readonly SearchValues<byte> ArrayScanTerms = SearchValues.Create("<([]R%"u8);

    public static bool AdvanceToDictEnd(ReadOnlySpan<byte> buffer, ref int i, out bool hadIndirectObjects, int maxDepth = DefaultMaxNestingDepth)
    {
        hadIndirectObjects = false;
        var effectiveMaxDepth = maxDepth > 0 ? maxDepth : DefaultMaxNestingDepth;
        int depth = 1;

        while (depth > 0)
        {
            var slice = buffer.Slice(i);
            var pos = slice.IndexOfAny(DictScanTerms);
            if (pos == -1)
            {
                return false;
            }

            var b = slice[pos];
            switch (b)
            {
                case (byte)'R':
                    {
                        var prevIdx = i + pos - 1;
                        if (prevIdx >= 0 && CommonUtil.IsWhiteSpace(buffer[prevIdx]))
                        {
                            hadIndirectObjects = true;
                        }
                        i += pos + 1;
                        continue;
                    }
                case (byte)'%':
                    {
                        var eol = slice.Slice(pos + 1).IndexOfAny((byte)'\r', (byte)'\n');
                        if (eol == -1)
                        {
                            return false;
                        }
                        i += pos + 1 + eol + 1;
                        continue;
                    }
                case (byte)'<':
                    {
                        if (slice.Length <= pos + 1)
                        {
                            return false;
                        }

                        if (slice[pos + 1] == (byte)'<')
                        {
                            if (depth >= effectiveMaxDepth)
                            {
                                throw new PdfLexerException($"Maximum nesting depth ({effectiveMaxDepth}) exceeded.");
                            }
                            depth++;
                            i += pos + 2;
                            continue;
                        }

                        var hexPos = pos;
                        if (!StringParser.AdvancePastHexString(slice, ref hexPos))
                        {
                            return false;
                        }
                        i += hexPos;
                        continue;
                    }
                case (byte)'>':
                    {
                        if (slice.Length <= pos + 1)
                        {
                            return false;
                        }

                        if (slice[pos + 1] == (byte)'>')
                        {
                            i += pos + 2;
                            depth--;
                            continue;
                        }

                        i += pos + 1;
                        continue;
                    }
                case (byte)'(':
                    {
                        i += pos;
                        if (!StringParser.AdvancePastStringLiteral(buffer, ref i))
                        {
                            return false;
                        }
                        continue;
                    }
            }
        }

        return true;
    }

    public static bool AdvanceToArrayEnd(ReadOnlySpan<byte> buffer, ref int i, out bool hadIndirectObjects, int maxDepth = DefaultMaxNestingDepth)
    {
        hadIndirectObjects = false;
        var effectiveMaxDepth = maxDepth > 0 ? maxDepth : DefaultMaxNestingDepth;
        ulong bits = 0UL;
        int depth = 1;

        while (depth > 0)
        {
            var inDict = (bits & (1UL << (depth - 1))) != 0;
            var slice = buffer.Slice(i);
            var pos = slice.IndexOfAny(inDict ? DictScanTerms : ArrayScanTerms);
            if (pos == -1)
            {
                return false;
            }

            var b = slice[pos];
            switch (b)
            {
                case (byte)'R':
                    {
                        var prevIdx = i + pos - 1;
                        if (prevIdx >= 0 && CommonUtil.IsWhiteSpace(buffer[prevIdx]))
                        {
                            hadIndirectObjects = true;
                        }
                        i += pos + 1;
                        continue;
                    }
                case (byte)'%':
                    {
                        var eol = slice.Slice(pos + 1).IndexOfAny((byte)'\r', (byte)'\n');
                        if (eol == -1)
                        {
                            return false;
                        }
                        i += pos + 1 + eol + 1;
                        continue;
                    }
                case (byte)'<':
                    {
                        if (slice.Length <= pos + 1)
                        {
                            return false;
                        }

                        if (slice[pos + 1] == (byte)'<')
                        {
                            if (depth >= effectiveMaxDepth)
                            {
                                throw new PdfLexerException($"Maximum nesting depth ({effectiveMaxDepth}) exceeded.");
                            }
                            i += pos + 2;
                            if (depth == 64)
                            {
                                return AdvanceToEndSpanDeep(buffer, ref i, bits, depth, pushIsDict: true, ref hadIndirectObjects, effectiveMaxDepth);
                            }
                            bits |= 1UL << depth;
                            depth++;
                            continue;
                        }

                        var hexPos = pos;
                        if (!StringParser.AdvancePastHexString(slice, ref hexPos))
                        {
                            return false;
                        }
                        i += hexPos;
                        continue;
                    }
                case (byte)'>':
                    {
                        if (slice.Length <= pos + 1)
                        {
                            return false;
                        }

                        if (slice[pos + 1] == (byte)'>')
                        {
                            i += pos + 2;
                            depth--;
                            continue;
                        }

                        i += pos + 1;
                        continue;
                    }
                case (byte)'(':
                    {
                        i += pos;
                        if (!StringParser.AdvancePastStringLiteral(buffer, ref i))
                        {
                            return false;
                        }
                        continue;
                    }
                case (byte)'[':
                    {
                        if (depth >= effectiveMaxDepth)
                        {
                            throw new PdfLexerException($"Maximum nesting depth ({effectiveMaxDepth}) exceeded.");
                        }
                        i += pos + 1;
                        if (depth == 64)
                        {
                            return AdvanceToEndSpanDeep(buffer, ref i, bits, depth, pushIsDict: false, ref hadIndirectObjects, effectiveMaxDepth);
                        }
                        bits &= ~(1UL << depth);
                        depth++;
                        continue;
                    }
                case (byte)']':
                    {
                        i += pos + 1;
                        depth--;
                        continue;
                    }
            }
        }

        return true;
    }

    private static bool AdvanceToEndSpanDeep(
        ReadOnlySpan<byte> buffer,
        ref int i,
        ulong bits,
        int stackCount,
        bool pushIsDict,
        ref bool hadIndirectObjects,
        int effectiveMaxDepth)
    {
        var rented = ArrayPool<bool>.Shared.Rent(effectiveMaxDepth);
        try
        {
            Span<bool> stackBuf = rented;
            for (int k = 0; k < stackCount; k++)
            {
                stackBuf[k] = (bits & (1UL << k)) != 0;
            }
            stackBuf[stackCount++] = pushIsDict;

            while (stackCount > 0)
            {
                var inDict = stackBuf[stackCount - 1];
                var slice = buffer.Slice(i);
                var pos = slice.IndexOfAny(inDict ? DictScanTerms : ArrayScanTerms);
                if (pos == -1)
                {
                    return false;
                }

                var b = slice[pos];
                switch (b)
                {
                    case (byte)'R':
                        {
                            var prevIdx = i + pos - 1;
                            if (prevIdx >= 0 && CommonUtil.IsWhiteSpace(buffer[prevIdx]))
                            {
                                hadIndirectObjects = true;
                            }
                            i += pos + 1;
                            continue;
                        }
                    case (byte)'%':
                        {
                            var eol = slice.Slice(pos + 1).IndexOfAny((byte)'\r', (byte)'\n');
                            if (eol == -1)
                            {
                                return false;
                            }
                            i += pos + 1 + eol + 1;
                            continue;
                        }
                    case (byte)'<':
                        {
                            if (slice.Length <= pos + 1)
                            {
                                return false;
                            }

                            if (slice[pos + 1] == (byte)'<')
                            {
                                if (stackCount >= effectiveMaxDepth)
                                {
                                    throw new PdfLexerException($"Maximum nesting depth ({effectiveMaxDepth}) exceeded.");
                                }
                                stackBuf[stackCount++] = true;
                                i += pos + 2;
                                continue;
                            }

                            var hexPos = pos;
                            if (!StringParser.AdvancePastHexString(slice, ref hexPos))
                            {
                                return false;
                            }
                            i += hexPos;
                            continue;
                        }
                    case (byte)'>':
                        {
                            if (slice.Length <= pos + 1)
                            {
                                return false;
                            }

                            if (slice[pos + 1] == (byte)'>')
                            {
                                i += pos + 2;
                                stackCount--;
                                continue;
                            }

                            i += pos + 1;
                            continue;
                        }
                    case (byte)'(':
                        {
                            i += pos;
                            if (!StringParser.AdvancePastStringLiteral(buffer, ref i))
                            {
                                return false;
                            }
                            continue;
                        }
                    case (byte)'[':
                        {
                            if (stackCount >= effectiveMaxDepth)
                            {
                                throw new PdfLexerException($"Maximum nesting depth ({effectiveMaxDepth}) exceeded.");
                            }
                            stackBuf[stackCount++] = false;
                            i += pos + 1;
                            continue;
                        }
                    case (byte)']':
                        {
                            i += pos + 1;
                            stackCount--;
                            continue;
                        }
                }
            }

            return true;
        }
        finally
        {
            ArrayPool<bool>.Shared.Return(rented);
        }
    }

    private static bool TryAdvanceToAny(ref SequenceReader<byte> reader, SearchValues<byte> terms)
    {
        while (!reader.End)
        {
            var span = reader.UnreadSpan;
            if (span.IsEmpty)
            {
                return false;
            }
            int idx = span.IndexOfAny(terms);
            if (idx >= 0)
            {
                reader.Advance(idx);
                return true;
            }
            reader.Advance(span.Length);
        }
        return false;
    }

    /// <summary>
    /// Advances to the end of dictionary. Note: Current dictionary tokens must already have been read.
    /// </summary>
    /// <param name="reader"></param>
    /// <param name="hadIndirectObjects"></param>
    /// <param name="maxDepth"></param>
    /// <returns>If completed successfully. False designates incomplete data.</returns>
    public static bool AdvanceToDictEnd(this ref SequenceReader<byte> reader, out bool hadIndirectObjects, int maxDepth = DefaultMaxNestingDepth)
    {
        hadIndirectObjects = false;
        var effectiveMaxDepth = maxDepth > 0 ? maxDepth : DefaultMaxNestingDepth;
        int depth = 1;

        while (depth > 0)
        {
            if (!TryAdvanceToAny(ref reader, DictScanTerms))
            {
                return false;
            }

            if (!reader.TryRead(out byte b))
            {
                return false;
            }

            switch (b)
            {
                case (byte)'R':
                    {
                        if (reader.Consumed > 1)
                        {
                            reader.Rewind(2);
                            if (!reader.TryRead(out var pb))
                            {
                                reader.Advance(2);
                                continue;
                            }
                            if (CommonUtil.IsWhiteSpace(pb))
                            {
                                hadIndirectObjects = true;
                            }
                            reader.Advance(1);
                        }
                        continue;
                    }
                case (byte)'%':
                    {
                        if (!reader.TryAdvanceToAny(CommonUtil.EOLs, true))
                        {
                            return false;
                        }
                        continue;
                    }
                case (byte)'<':
                    {
                        if (!reader.TryPeek(out byte b2))
                        {
                            return false;
                        }

                        if (b2 == (byte)'<')
                        {
                            if (depth >= effectiveMaxDepth)
                            {
                                throw new PdfLexerException($"Maximum nesting depth ({effectiveMaxDepth}) exceeded.");
                            }
                            reader.TryRead(out _);
                            depth++;
                            continue;
                        }

                        if (!reader.TryAdvanceTo((byte)'>', true))
                        {
                            return false;
                        }
                        continue;
                    }
                case (byte)'>':
                    {
                        if (!reader.TryPeek(out byte b2))
                        {
                            return false;
                        }

                        if (b2 == (byte)'>')
                        {
                            if (!reader.TryRead(out _))
                            {
                                return false;
                            }
                            depth--;
                            continue;
                        }
                        continue;
                    }
                case (byte)'(':
                    {
                        reader.Rewind(1);
                        if (!StringParser.AdvancePastStringLiteral(ref reader))
                        {
                            return false;
                        }
                        continue;
                    }
            }
        }

        return true;
    }

    public static bool AdvanceToArrayEnd(this ref SequenceReader<byte> reader, out bool hadIndirectObjects, int maxDepth = DefaultMaxNestingDepth)
    {
        hadIndirectObjects = false;
        var effectiveMaxDepth = maxDepth > 0 ? maxDepth : DefaultMaxNestingDepth;
        ulong bits = 0UL;
        int depth = 1;

        while (depth > 0)
        {
            var inDict = (bits & (1UL << (depth - 1))) != 0;
            if (!TryAdvanceToAny(ref reader, inDict ? DictScanTerms : ArrayScanTerms))
            {
                return false;
            }

            if (!reader.TryRead(out byte b))
            {
                return false;
            }

            switch (b)
            {
                case (byte)'R':
                    {
                        if (reader.Consumed > 1)
                        {
                            reader.Rewind(2);
                            if (!reader.TryRead(out var pb))
                            {
                                reader.Advance(2);
                                continue;
                            }
                            if (CommonUtil.IsWhiteSpace(pb))
                            {
                                hadIndirectObjects = true;
                            }
                            reader.Advance(1);
                        }
                        continue;
                    }
                case (byte)'%':
                    {
                        if (!reader.TryAdvanceToAny(CommonUtil.EOLs, true))
                        {
                            return false;
                        }
                        continue;
                    }
                case (byte)'<':
                    {
                        if (!reader.TryPeek(out byte b2))
                        {
                            return false;
                        }

                        if (b2 == (byte)'<')
                        {
                            if (depth >= effectiveMaxDepth)
                            {
                                throw new PdfLexerException($"Maximum nesting depth ({effectiveMaxDepth}) exceeded.");
                            }
                            reader.TryRead(out _);
                            if (depth == 64)
                            {
                                return AdvanceToEndSequenceDeep(ref reader, bits, depth, pushIsDict: true, ref hadIndirectObjects, effectiveMaxDepth);
                            }
                            bits |= 1UL << depth;
                            depth++;
                            continue;
                        }

                        if (!reader.TryAdvanceTo((byte)'>', true))
                        {
                            return false;
                        }
                        continue;
                    }
                case (byte)'>':
                    {
                        if (!reader.TryPeek(out byte b2))
                        {
                            return false;
                        }

                        if (b2 == (byte)'>')
                        {
                            if (!reader.TryRead(out _))
                            {
                                return false;
                            }
                            depth--;
                            continue;
                        }
                        continue;
                    }
                case (byte)'(':
                    {
                        reader.Rewind(1);
                        if (!StringParser.AdvancePastStringLiteral(ref reader))
                        {
                            return false;
                        }
                        continue;
                    }
                case (byte)'[':
                    {
                        if (depth >= effectiveMaxDepth)
                        {
                            throw new PdfLexerException($"Maximum nesting depth ({effectiveMaxDepth}) exceeded.");
                        }
                        if (depth == 64)
                        {
                            return AdvanceToEndSequenceDeep(ref reader, bits, depth, pushIsDict: false, ref hadIndirectObjects, effectiveMaxDepth);
                        }
                        bits &= ~(1UL << depth);
                        depth++;
                        continue;
                    }
                case (byte)']':
                    {
                        depth--;
                        continue;
                    }
            }
        }

        return true;
    }

    private static bool AdvanceToEndSequenceDeep(
        ref SequenceReader<byte> reader,
        ulong bits,
        int stackCount,
        bool pushIsDict,
        ref bool hadIndirectObjects,
        int effectiveMaxDepth)
    {
        var rented = ArrayPool<bool>.Shared.Rent(effectiveMaxDepth);
        try
        {
            Span<bool> stackBuf = rented;
            for (int k = 0; k < stackCount; k++)
            {
                stackBuf[k] = (bits & (1UL << k)) != 0;
            }
            stackBuf[stackCount++] = pushIsDict;

            while (stackCount > 0)
            {
                var inDict = stackBuf[stackCount - 1];
                if (!TryAdvanceToAny(ref reader, inDict ? DictScanTerms : ArrayScanTerms))
                {
                    return false;
                }

                if (!reader.TryRead(out byte b))
                {
                    return false;
                }

                switch (b)
                {
                    case (byte)'R':
                        {
                            if (reader.Consumed > 1)
                            {
                                reader.Rewind(2);
                                if (!reader.TryRead(out var pb))
                                {
                                    reader.Advance(2);
                                    continue;
                                }
                                if (CommonUtil.IsWhiteSpace(pb))
                                {
                                    hadIndirectObjects = true;
                                }
                                reader.Advance(1);
                            }
                            continue;
                        }
                    case (byte)'%':
                        {
                            if (!reader.TryAdvanceToAny(CommonUtil.EOLs, true))
                            {
                                return false;
                            }
                            continue;
                        }
                    case (byte)'<':
                        {
                            if (!reader.TryPeek(out byte b2))
                            {
                                return false;
                            }

                            if (b2 == (byte)'<')
                            {
                                if (stackCount >= effectiveMaxDepth)
                                {
                                    throw new PdfLexerException($"Maximum nesting depth ({effectiveMaxDepth}) exceeded.");
                                }
                                reader.TryRead(out _);
                                stackBuf[stackCount++] = true;
                                continue;
                            }

                            if (!reader.TryAdvanceTo((byte)'>', true))
                            {
                                return false;
                            }
                            continue;
                        }
                    case (byte)'>':
                        {
                            if (!reader.TryPeek(out byte b2))
                            {
                                return false;
                            }

                            if (b2 == (byte)'>')
                            {
                                if (!reader.TryRead(out _))
                                {
                                    return false;
                                }
                                stackCount--;
                                continue;
                            }
                            continue;
                        }
                    case (byte)'(':
                        {
                            reader.Rewind(1);
                            if (!StringParser.AdvancePastStringLiteral(ref reader))
                            {
                                return false;
                            }
                            continue;
                        }
                    case (byte)'[':
                        {
                            if (stackCount >= effectiveMaxDepth)
                            {
                                throw new PdfLexerException($"Maximum nesting depth ({effectiveMaxDepth}) exceeded.");
                            }
                            stackBuf[stackCount++] = false;
                            continue;
                        }
                    case (byte)']':
                        {
                            stackCount--;
                            continue;
                        }
                }
            }

            return true;
        }
        finally
        {
            ArrayPool<bool>.Shared.Return(rented);
        }
    }
}
