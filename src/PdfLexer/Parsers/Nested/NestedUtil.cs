﻿using System.Buffers;

namespace PdfLexer.Parsers.Nested;

internal static class NestedUtil
{
    internal const int DefaultMaxNestingDepth = 128;

    internal static byte[] dictScanTerms = new byte[5]
    {
        (byte)'<', (byte)'>', (byte)'(', (byte)'R', (byte)'%'
    };

    internal static byte[] arrayScanTerms = new byte[6]
    {
        (byte)'<', (byte)'(', (byte)'[', (byte)']', (byte)'R', (byte)'%'
    };

    public static bool AdvanceToDictEnd(ReadOnlySpan<byte> buffer, ref int i, out bool hadIndirectObjects, int maxDepth = DefaultMaxNestingDepth)
        => AdvanceToEndSpan(buffer, ref i, startIsDict: true, out hadIndirectObjects, maxDepth);

    public static bool AdvanceToArrayEnd(ReadOnlySpan<byte> buffer, ref int i, out bool hadIndirectObjects, int maxDepth = DefaultMaxNestingDepth)
        => AdvanceToEndSpan(buffer, ref i, startIsDict: false, out hadIndirectObjects, maxDepth);

    private static bool AdvanceToEndSpan(ReadOnlySpan<byte> buffer, ref int i, bool startIsDict, out bool hadIndirectObjects, int maxDepth)
    {
        hadIndirectObjects = false;
        var effectiveMaxDepth = maxDepth > 0 ? maxDepth : DefaultMaxNestingDepth;
        Span<bool> stackBuf = stackalloc bool[128];
        bool[]? rented = null;
        int stackCount = 1;
        stackBuf[0] = startIsDict;

        try
        {
            while (stackCount > 0)
            {
                var inDict = stackBuf[stackCount - 1];
                var slice = buffer.Slice(i);
                var pos = slice.IndexOfAny(inDict ? dictScanTerms : arrayScanTerms);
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
                                if (stackCount == stackBuf.Length)
                                {
                                    int newCap = Math.Min(effectiveMaxDepth, stackBuf.Length * 2);
                                    var next = ArrayPool<bool>.Shared.Rent(newCap);
                                    stackBuf.Slice(0, stackCount).CopyTo(next);
                                    if (rented != null)
                                    {
                                        ArrayPool<bool>.Shared.Return(rented);
                                    }
                                    rented = next;
                                    stackBuf = next;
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
                            if (stackCount == stackBuf.Length)
                            {
                                int newCap = Math.Min(effectiveMaxDepth, stackBuf.Length * 2);
                                var next = ArrayPool<bool>.Shared.Rent(newCap);
                                stackBuf.Slice(0, stackCount).CopyTo(next);
                                if (rented != null)
                                {
                                    ArrayPool<bool>.Shared.Return(rented);
                                }
                                rented = next;
                                stackBuf = next;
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
            if (rented != null)
            {
                ArrayPool<bool>.Shared.Return(rented);
            }
        }
    }

    public static bool AdvanceToArrayEnd(this ref SequenceReader<byte> reader, out bool hadIndirectObjects, int maxDepth = DefaultMaxNestingDepth)
        => AdvanceToEndSequence(ref reader, startIsDict: false, out hadIndirectObjects, maxDepth);

    /// <summary>
    /// Advances to the end of dictionary. Note: Current dictionary tokens must already have been read.
    /// </summary>
    /// <param name="reader"></param>
    /// <param name="hadIndirectObjects"></param>
    /// <param name="maxDepth"></param>
    /// <returns>If completed successfully. False designates incomplete data.</returns>
    public static bool AdvanceToDictEnd(this ref SequenceReader<byte> reader, out bool hadIndirectObjects, int maxDepth = DefaultMaxNestingDepth)
        => AdvanceToEndSequence(ref reader, startIsDict: true, out hadIndirectObjects, maxDepth);

    private static bool AdvanceToEndSequence(ref SequenceReader<byte> reader, bool startIsDict, out bool hadIndirectObjects, int maxDepth)
    {
        hadIndirectObjects = false;
        var effectiveMaxDepth = maxDepth > 0 ? maxDepth : DefaultMaxNestingDepth;
        Span<bool> stackBuf = stackalloc bool[128];
        bool[]? rented = null;
        int stackCount = 1;
        stackBuf[0] = startIsDict;

        try
        {
            while (stackCount > 0)
            {
                var inDict = stackBuf[stackCount - 1];
                if (!reader.TryAdvanceToAny(inDict ? dictScanTerms : arrayScanTerms, false))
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
                                if (stackCount == stackBuf.Length)
                                {
                                    int newCap = Math.Min(effectiveMaxDepth, stackBuf.Length * 2);
                                    var next = ArrayPool<bool>.Shared.Rent(newCap);
                                    stackBuf.Slice(0, stackCount).CopyTo(next);
                                    if (rented != null)
                                    {
                                        ArrayPool<bool>.Shared.Return(rented);
                                    }
                                    rented = next;
                                    stackBuf = next;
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
                            if (stackCount == stackBuf.Length)
                            {
                                int newCap = Math.Min(effectiveMaxDepth, stackBuf.Length * 2);
                                var next = ArrayPool<bool>.Shared.Rent(newCap);
                                stackBuf.Slice(0, stackCount).CopyTo(next);
                                if (rented != null)
                                {
                                    ArrayPool<bool>.Shared.Return(rented);
                                }
                                rented = next;
                                stackBuf = next;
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
            if (rented != null)
            {
                ArrayPool<bool>.Shared.Return(rented);
            }
        }
    }
}
