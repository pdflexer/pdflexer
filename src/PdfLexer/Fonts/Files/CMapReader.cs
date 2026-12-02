using PdfLexer.Lexing;
using System.Buffers.Text;
using System.Text;

namespace PdfLexer.Fonts.Files;

internal class CMapReader
{
    internal enum ToUnicodeState
    {
        None,
        ReadChars,
        ReadCids,
        ReadCidRange,
        ReadRange,
        ReadSpace
    }

    private static byte[] spaceStart = Encoding.ASCII.GetBytes("begincodespacerange");
    private static byte[] spaceEnd = Encoding.ASCII.GetBytes("endcodespacerange");
    private static byte[] charStart = Encoding.ASCII.GetBytes("beginbfchar");
    private static byte[] charEnd = Encoding.ASCII.GetBytes("endbfchar");
    private static byte[] cidStart = Encoding.ASCII.GetBytes("begincidchar");
    private static byte[] cidEnd = Encoding.ASCII.GetBytes("endcidchar");
    private static byte[] cidRangeStart = Encoding.ASCII.GetBytes("begincidrange");
    private static byte[] cidRangeEnd = Encoding.ASCII.GetBytes("endcidrange");
    private static byte[] rangeStart = Encoding.ASCII.GetBytes("beginbfrange");
    private static byte[] rangeEnd = Encoding.ASCII.GetBytes("endbfrange");
    private static byte[] wmode = Encoding.ASCII.GetBytes("/WMode");
    private static UnicodeEncoding ucBO = new UnicodeEncoding(true, true, false);
    private static UnicodeEncoding uc = new UnicodeEncoding(true, false, false);
    internal static void ExpandBfRanges(Dictionary<uint, Glyph> glyphs, List<BfRange> bfRanges, uint maxCodePoint)
    {
        for (int i = bfRanges.Count - 1; i >= 0; i--)
        {
            var r = bfRanges[i];
            if (r.Start > maxCodePoint) continue;
            uint end = Math.Min(maxCodePoint, r.End);
            for (uint cp = r.Start; cp <= end; cp++)
            {
                if (!glyphs.ContainsKey(cp))
                {
                    r.TryMap(cp, out var ch, out var mc);
                    glyphs[cp] = new Glyph
                    {
                        CodePoint = cp,
                        Char = ch,
                        MultiChar = mc
                    };
                }
                if (cp == maxCodePoint) break;
            }
        }
    }

    internal static (List<CRange> Ranges, Dictionary<uint, Glyph> Glyphs, List<BfRange> BfRanges, Dictionary<uint, CResult> Cids, List<CidRange> CidRanges, bool isVertical) ReadCMap(
        ParsingContext ctx,
        ReadOnlySpan<byte> data,
        bool skipGlyphs = false)
    {
        var isVertical = false;
        var ranges = new List<CRange>();
        var glyphs = new Dictionary<uint, Glyph>();
        var bfRanges = new List<BfRange>();
        var cids = new Dictionary<uint, CResult>();
        var cidRanges = new List<CidRange>();
        List<(int Bytes, uint Cp)>? missing = null;
        List<(int Bytes, uint Start, uint End)>? missingSpans = null;

        ToUnicodeState state = ToUnicodeState.None;
        Span<byte> buffer = stackalloc byte[256];
        int bufferUsed = 0;
        var scanner = new Scanner(ctx, data);

        PdfTokenType type = PdfTokenType.Unknown;

        try
        {
            while ((type = scanner.Peek()) != PdfTokenType.EOS)
            {
                if (type == PdfTokenType.Unknown)
                {
                    var token = scanner.GetCurrentData();
                    if (token.SequenceEqual(charStart))
                    {
                        state = skipGlyphs ? ToUnicodeState.None : ToUnicodeState.ReadChars;
                    }
                    else if (token.SequenceEqual(charEnd))
                    {
                        state = ToUnicodeState.None;
                    }
                    else if (token.SequenceEqual(rangeStart))
                    {
                        state = skipGlyphs ? ToUnicodeState.None : ToUnicodeState.ReadRange;
                    }
                    else if (token.SequenceEqual(cidStart))
                    {
                        state = ToUnicodeState.ReadCids;
                    }
                    else if (token.SequenceEqual(cidRangeStart))
                    {
                        state = ToUnicodeState.ReadCidRange;
                    }
                    else if (token.SequenceEqual(rangeEnd))
                    {
                        state = ToUnicodeState.None;
                    }
                    else if (token.SequenceEqual(spaceStart))
                    {
                        state = ToUnicodeState.ReadSpace;
                    }
                    else if (token.SequenceEqual(spaceEnd))
                    {
                        state = ToUnicodeState.None;
                    }
                    else if (token.SequenceEqual(cidEnd))
                    {
                        state = ToUnicodeState.None;
                    }
                    else if (token.SequenceEqual(cidRangeEnd))
                    {
                        state = ToUnicodeState.None;
                    }
                    scanner.SkipCurrent();
                    continue;
                }

                if (state == ToUnicodeState.ReadChars)
                {
                    var g = new Glyph();

                    // c1
                    var token = scanner.GetCurrentData();
                    g.CodePoint = ReadCodePoint(ctx, token, buffer);
                    // g.Bytes = (token.Length - 2) / 2;
                    scanner.SkipCurrent();

                    // vals ->
                    type = scanner.Peek();
                    token = scanner.GetCurrentData();
                    switch (type)
                    {
                        case PdfTokenType.StringStart:

                            AddStringVal(ctx, g, token, buffer);
                            break;
                        case PdfTokenType.NameObj:
                            // todo lookup fallback for postscript names (not technically allowed in tounicode)
                            break;
                    }

                    glyphs[g.CodePoint.Value] = g;
                }
                else if (state == ToUnicodeState.ReadCids)
                {
                    var c = new CResult();

                    // c1
                    var token = scanner.GetCurrentData();
                    var cpBytes = (token.Length - 2) / 2;
                    var cp = ReadCodePoint(ctx, token, buffer);
                    scanner.SkipCurrent();

                    type = scanner.Peek();
                    token = scanner.GetCurrentData();
                    switch (type)
                    {
                        case PdfTokenType.NumericObj:
                            if (Utf8Parser.TryParse(token, out uint value, out int bytes))
                            {
                                c.Code = value;
                            }
                            break;
                    }

                    cids[cp] = c;
                    CheckRange(cpBytes, cp);
                }
                else if (state == ToUnicodeState.ReadCidRange)
                {
                    // c1
                    var token = scanner.GetCurrentData();
                    var bytes = (token.Length - 2) / 2;
                    var cp1 = ReadCodePoint(ctx, token, buffer);
                    scanner.SkipCurrent();
                    // c2
                    type = scanner.Peek();
                    token = scanner.GetCurrentData();
                    var cp2 = ReadCodePoint(ctx, token, buffer);
                    scanner.SkipCurrent();


                    type = scanner.Peek();
                    token = scanner.GetCurrentData();
                    if (cp2 < cp1)
                    {
                        scanner.SkipCurrent();
                        continue;
                    }

                    switch (type)
                    {
                        case PdfTokenType.NumericObj:
                            if (Utf8Parser.TryParse(token, out uint value, out bufferUsed))
                            {
                                cidRanges.Add(new CidRange(cp1, cp2, value));
                                RemoveInRange(cids, cp1, cp2);
                                CheckRangeSpan(bytes, cp1, cp2);
                            }
                            break;
                    }
                }
                else if (state == ToUnicodeState.ReadRange)
                {
                    // c1
                    var token = scanner.GetCurrentData();
                    var cp1 = ReadCodePoint(ctx, token, buffer);
                    scanner.SkipCurrent();
                    // c2
                    type = scanner.Peek();
                    token = scanner.GetCurrentData();
                    var cp2 = ReadCodePoint(ctx, token, buffer);
                    scanner.SkipCurrent();


                    type = scanner.Peek();
                    token = scanner.GetCurrentData();
                    if (cp2 < cp1)
                    {
                        scanner.SkipCurrent();
                        continue;
                    }

                    var ct = (int)(cp2 - cp1);
                    switch (type)
                    {
                        case PdfTokenType.StringStart:
                            bufferUsed = ctx.StringParser.ConvertBytes(token, buffer);
                            if (bufferUsed == 2)
                            {
                                uint baseCode = (uint)((buffer[0] << 8) | buffer[1]);
                                bfRanges.Add(new BfRange(cp1, cp2, baseCode, null));
                                RemoveInRange(glyphs, cp1, cp2);
                            }
                            else if (bufferUsed == 4 && buffer[0] == 0xFE && buffer[1] == 0xFF)
                            {
                                uint baseCode = (uint)((buffer[2] << 8) | buffer[3]);
                                bfRanges.Add(new BfRange(cp1, cp2, baseCode, null));
                                RemoveInRange(glyphs, cp1, cp2);
                            }
                            else if (bufferUsed > 0)
                            {
                                bfRanges.Add(new BfRange(cp1, cp2, 0, buffer.Slice(0, bufferUsed).ToArray()));
                                RemoveInRange(glyphs, cp1, cp2);
                            }
                            break;
                        case PdfTokenType.ArrayStart:
                            for (var c = 0; c <= ct; c++)
                            {
                                scanner.SkipCurrent();
                                type = scanner.Peek();
                                token = scanner.GetCurrentData();
                                try
                                {
                                    bufferUsed = ctx.StringParser.ConvertBytes(token, buffer);
                                }
                                catch(Exception e)
                                {
                                    ctx.Error("CMap parsing error: " + e.Message);
                                    continue;
                                }
                                var g = new Glyph();
                                // g.Bytes = bytes;
                                g.CodePoint = cp1 + (uint)c;
                                AddStringVal(g, buffer.Slice(0, bufferUsed));
                                glyphs[g.CodePoint.Value] = g;
                            }
                            scanner.SkipCurrent(); // ]
                            break;
                    }
                }
                else if (state == ToUnicodeState.ReadSpace)
                {
                    // c1
                    var token = scanner.GetCurrentData();
                    var bytes = (token.Length - 2) / 2;
                    var cp1 = ReadCodePoint(ctx, token, buffer);
                    scanner.SkipCurrent();
                    // c2
                    type = scanner.Peek();
                    token = scanner.GetCurrentData();
                    var cp2 = ReadCodePoint(ctx, token, buffer);
                    ranges.Add(new CRange
                    {
                        Start = cp1,
                        End = cp2,
                        Bytes = bytes
                    });
                }
                else if (state == ToUnicodeState.None && type == PdfTokenType.NameObj)
                {
                    var token = scanner.GetCurrentData();
                    if (token.SequenceEqual(wmode))
                    {
                        scanner.SkipCurrent();
                        var wm = scanner.Peek();
                        if (wm == PdfTokenType.NumericObj)
                        {
                            var num = scanner.GetCurrentObject().GetAs<PdfNumber>();
                            if (num != null && num == 1)
                            {
                                isVertical = true;
                            }
                        }
                    }
                }
                scanner.SkipCurrent();
            }
        }
        catch (Exception e)
        {
            ctx.Error("CMap parsing error: " + e.Message);
        }


        void CheckRange(int bytes, uint cp)
        {
            foreach (var rng in ranges!)
            {
                if (rng.Start <= cp && rng.End >= cp)
                {
                    return;
                }
            }
            (missing ??= new List<(int, uint)>()).Add((bytes, cp));
        }

        void CheckRangeSpan(int bytes, uint cp1, uint cp2)
        {
            foreach (var rng in ranges!)
            {
                if (rng.Start <= cp1 && rng.End >= cp2)
                {
                    return;
                }
            }
            if ((ulong)cp2 - cp1 <= 64)
            {
                for (uint c = cp1; c <= cp2; c++)
                {
                    CheckRange(bytes, c);
                    if (c == uint.MaxValue) break;
                }
            }
            else
            {
                (missingSpans ??= new List<(int, uint, uint)>()).Add((bytes, cp1, cp2));
            }
        }

        if (missing != null && missing.Count > 0)
        {
            foreach (var grp in missing.GroupBy(x => x.Bytes))
            {
                var bytes = grp.Key;
                var sorted = grp.Select(x => x.Cp).OrderBy(x => x).ToList();
                uint start = 0;
                uint last = 0;
                bool hasStart = false;
                foreach (var cp in sorted)
                {
                    if (!hasStart)
                    {
                        last = start = cp;
                        hasStart = true;
                        continue;
                    }
                    if (cp != last + 1)
                    {
                        ranges.Add(new CRange
                        {
                            Bytes = bytes,
                            Start = start,
                            End = last
                        });
                        last = start = cp;
                        continue;
                    }

                    last = cp;
                }
                if (hasStart)
                {
                    ranges.Add(new CRange
                    {
                        Bytes = bytes,
                        Start = start,
                        End = last
                    });
                }
            }
        }

        if (missingSpans != null)
        {
            foreach (var (bytes, s, e) in missingSpans)
            {
                ranges.Add(new CRange
                {
                    Bytes = bytes,
                    Start = s,
                    End = e
                });
            }
        }

        return (ranges, glyphs, bfRanges, cids, cidRanges, isVertical);
    }

    private static void RemoveInRange<T>(Dictionary<uint, T> dict, uint start, uint end)
    {
        if (dict.Count == 0 || end < start)
        {
            return;
        }
        ulong span = (ulong)end - start;
        if (span < (ulong)dict.Count)
        {
            for (uint c = start; c <= end; c++)
            {
                dict.Remove(c);
                if (c == uint.MaxValue) break;
            }
        }
        else
        {
            List<uint>? toRemove = null;
            foreach (var k in dict.Keys)
            {
                if (k >= start && k <= end)
                {
                    (toRemove ??= new List<uint>()).Add(k);
                }
            }
            if (toRemove != null)
            {
                foreach (var k in toRemove)
                {
                    dict.Remove(k);
                }
            }
        }
    }

    private static uint ReadCodePoint(ParsingContext ctx, ReadOnlySpan<byte> token, Span<byte> buffer)
    {
        int bufferUsed = ctx.StringParser.ConvertBytes(token, buffer);
        if (bufferUsed <= 0)
        {
            return 0;
        }

        uint cp = buffer[0];
        for (var i = 1; i < bufferUsed; i++)
        {
            cp = cp << 8 | buffer[i];
        }
        return cp;
    }

    private static void AddStringVal(ParsingContext ctx, Glyph g, ReadOnlySpan<byte> token, Span<byte> buffer)
    {
        int bufferUsed = ctx.StringParser.ConvertBytes(token, buffer);
        AddStringVal(g, buffer.Slice(0, bufferUsed));
    }
    private static void AddStringVal(ParsingContext ctx, CResult g, ReadOnlySpan<byte> token, Span<byte> buffer)
    {
        int bufferUsed = ctx.StringParser.ConvertBytes(token, buffer);
        var slice = buffer.Slice(0, bufferUsed);
        string value = (slice.Length > 2 && slice[0] == 0xFE && slice[1] == 0xFF)
            ? ucBO.GetString(slice)
            : uc.GetString(slice);

        if (value.Length == 1)
        {
            g.Code = value[0];
        }
        else
        {
            g.MultiChar = value;
        }
    }
    private static void AddStringVal(Glyph g, Span<byte> buffer)
    {
        string value;
        if (buffer.Length > 2 && buffer[0] == 0xFE && buffer[1] == 0xFF)
        {
            value = ucBO.GetString(buffer);
        }
        else
        {
            value = uc.GetString(buffer);
        }

        if (value.Length == 1)
        {
            g.Char = value[0];
        }
        else
        {
            g.MultiChar = value;
        }
    }
}
