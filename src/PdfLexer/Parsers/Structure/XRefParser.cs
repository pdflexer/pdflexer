using System.Buffers;
using System.Diagnostics;
using System.IO.Pipelines;
using PdfLexer.IO;
using PdfLexer.Lexing;

namespace PdfLexer.Parsers.Structure;

internal class XRefParser
{
    private const int XrefBackScan = 1024;
    public static byte[] startxref = new byte[9] {
        (byte)'s',(byte)'t',(byte)'a',(byte)'r',(byte)'t',(byte)'x',(byte)'r',(byte)'e',(byte)'f'
    };
    public static byte[] Trailer = new byte[7] {
        (byte)'t',(byte)'r',(byte)'a',(byte)'i',(byte)'l',(byte)'e',(byte)'r'
    };
    public static byte[] xref = new byte[4] {
        (byte)'x',(byte)'r',(byte)'e',(byte)'f'
    };
    public static byte[] oel = new byte[] {
        (byte)'\r',(byte)'\n',(byte)'e',(byte)'f'
    };
    private readonly ParsingContext _ctx;

    public XRefParser(ParsingContext ctx)
    {
        _ctx = ctx;
    }

    public (Dictionary<ulong, XRefEntry>, PdfDictionary?) LoadCrossReferences(IPdfDataSource pdf)
    {
        (List<XRefEntry> Refs, PdfDictionary Trailer) results = default;
        try
        {
            results = LoadCrossReference(pdf);
        }
        catch (Exception e)
        {
            _ctx.Error("Error during crossref parsing: " + e.Message);
            using var str = pdf.GetStream(_ctx, 0);
            results = StructuralRepairs.BuildFromRawData(_ctx, str);
        }

        var entries = new Dictionary<ulong, XRefEntry>(results.Refs.Count);
        bool uniqueObjNums = true;
        int prevObjNum = -1;
        for (int i = 0; i < results.Refs.Count; i++)
        {
            int objNum = results.Refs[i].Reference.ObjectNumber;
            if (objNum <= prevObjNum)
            {
                uniqueObjNums = false;
                break;
            }
            prevObjNum = objNum;
        }

        if (uniqueObjNums)
        {
            for (int i = 0; i < results.Refs.Count; i++)
            {
                var entry = results.Refs[i];
                entries[entry.Reference.GetId()] = entry;
            }
        }
        else
        {
            var seenByObjNum = new Dictionary<int, ulong>(results.Refs.Count);
            Dictionary<int, List<ulong>>? extraByObjNum = null;
            foreach (var entry in results.Refs)
            {
                var objNum = entry.Reference.ObjectNumber;
                var id = entry.Reference.GetId();
                if (entry.IsFree)
                {
                    if (seenByObjNum.TryGetValue(objNum, out var prevId) && prevId != id)
                    {
                        entries.Remove(prevId);
                    }
                    if (extraByObjNum != null && extraByObjNum.TryGetValue(objNum, out var extras))
                    {
                        foreach (var exId in extras)
                        {
                            if (exId != id)
                            {
                                entries.Remove(exId);
                            }
                        }
                        extras.Clear();
                    }
                    seenByObjNum[objNum] = id;
                }
                else
                {
                    if (!seenByObjNum.TryGetValue(objNum, out var existingId))
                    {
                        seenByObjNum[objNum] = id;
                    }
                    else if (existingId != id)
                    {
                        extraByObjNum ??= new Dictionary<int, List<ulong>>();
                        if (!extraByObjNum.TryGetValue(objNum, out var extras))
                        {
                            extras = new List<ulong>();
                            extraByObjNum[objNum] = extras;
                        }
                        if (!extras.Contains(id))
                        {
                            extras.Add(id);
                        }
                    }
                }
                entries[id] = entry;
            }
        }
        UpdateRefs(entries);

        pdf.Document.IsEncrypted = results.Trailer?.ContainsKey(PdfName.Encrypt) ?? false;
        return (entries, results.Trailer);

        void UpdateRefs(Dictionary<ulong, XRefEntry> entryMap)
        {
            if (entryMap.Count == 0)
            {
                return;
            }
            var ordered = new List<XRefEntry>(entryMap.Count);
            foreach (var entry in entryMap.Values)
            {
                if (entry.Type == XRefType.Normal && !entry.IsFree)
                {
                    entry.Source = pdf;
                    if (entry.Offset >= 0 && entry.Offset < pdf.TotalBytes)
                    {
                        ordered.Add(entry);
                    }
                }
            }
            if (ordered.Count == 0)
            {
                return;
            }
            ordered.Sort(static (a, b) => a.Offset.CompareTo(b.Offset));
            for (var i = 0; i < ordered.Count; i++)
            {
                var entry = ordered[i];
                if (i + 1 < ordered.Count)
                {
                    long diff = ordered[i + 1].Offset - entry.Offset;
                    entry.MaxLength = (int)Math.Min(int.MaxValue, diff);
                }
            }
            for (var i = ordered.Count - 2; i >= 0; i--)
            {
                // if two have same offset.. propagate next max length backwards
                if (ordered[i].MaxLength == 0)
                {
                    ordered[i].MaxLength = ordered[i + 1].MaxLength;
                }
            }
            ordered[^1].MaxLength = (int)Math.Min(int.MaxValue, pdf.TotalBytes - ordered[^1].Offset);
        }
    }

    internal (List<XRefEntry>, PdfDictionary) LoadCrossReference(IPdfDataSource source)
    {
        if (source.TotalBytes == 0)
        {
            throw new PdfLexerException("Empty PDF source.");
        }

        long readStart = Math.Max(0, source.TotalBytes - XrefBackScan);
        int readLen = (int)Math.Min(XrefBackScan, source.TotalBytes - readStart);
        source.GetData(_ctx, readStart, readLen, out var tail);
        long strStart = -1;
        var searchSpan = tail;
        while (true)
        {
            int idx = searchSpan.LastIndexOf(startxref);
            if (idx < 0)
            {
                break;
            }
            bool boundaryBefore = idx == 0 || CommonUtil.IsDelimiterOrWhiteSpace(searchSpan[idx - 1]);
            int after = idx + startxref.Length;
            bool boundaryAfter = after < searchSpan.Length && CommonUtil.IsDelimiterOrWhiteSpace(searchSpan[after]);
            if (boundaryBefore && boundaryAfter)
            {
                var tokStart = PdfSpanLexer.TryReadNextToken(searchSpan, out var nt, after, out var tokLen);
                if (tokStart != -1 && nt == PdfTokenType.NumericObj)
                {
                    var num = _ctx.NumberParser.Parse(searchSpan, tokStart, tokLen);
                    long val = num;
                    if (val < 0 || val >= source.TotalBytes)
                    {
                        throw new PdfLexerException($"XRef offset larger than document size, {val} ({source.TotalBytes} size)");
                    }
                    strStart = val;
                    break;
                }
            }
            searchSpan = searchSpan.Slice(0, idx);
        }
        if (strStart < 0)
        {
            throw new PdfLexerException("Unable to find startxref token.");
        }

        var read = new HashSet<long>();
        var sections = new List<List<XRefEntry>>();
        PdfDictionary? original = null;
        long nextOffset = strStart;

        while (read.Add(nextOffset))
        {
            var sectionEntries = new List<XRefEntry>();
            using var stream = source.GetStream(_ctx, nextOffset);
            var pipe = _ctx.Options.CreateReader(stream);
            try
            {
                var scanner = new PipeScanner(_ctx, pipe, Eagerness.FullEager);
                var result = scanner.Peek();
                if (result == PdfTokenType.Xref)
                {
                    scanner.SkipCurrent();
                    var seq = scanner.ReadTo(Trailer);

                    GetEntries(seq.IsSingleSegment ? seq.FirstSpan : seq.ToArray(), sectionEntries);

                    scanner.SkipExpected(PdfTokenType.Trailer);
                    var dict = scanner.GetCurrentObject().GetAs<PdfDictionary>();
                    if (original == null)
                    {
                        original = dict;
                    }
                    else
                    {
                        foreach (var item in dict)
                        {
                            if (!original.ContainsKey(item.Key))
                            {
                                original[item.Key] = item.Value;
                            }
                        }
                    }

                    if (dict.TryGetValue<PdfNumber>(PdfName.XRefStm, out var xstmOffsetNum))
                    {
                        long xstmOffset = xstmOffsetNum;
                        if (xstmOffset < 0 || xstmOffset >= source.TotalBytes)
                        {
                            _ctx.Error($"Invalid /XRefStm offset {xstmOffset} (document size {source.TotalBytes}).");
                        }
                        else if (read.Add(xstmOffset))
                        {
                            var xstmEntries = new List<XRefEntry>();
                            try
                            {
                                ReadXRefStreamAt(xstmOffset, xstmEntries, mergeTrailer: false);
                                var liveTableObjs = new HashSet<int>();
                                foreach (var se in sectionEntries)
                                {
                                    if (!se.IsFree)
                                    {
                                        liveTableObjs.Add(se.Reference.ObjectNumber);
                                    }
                                }
                                foreach (var xe in xstmEntries)
                                {
                                    if (!liveTableObjs.Contains(xe.Reference.ObjectNumber))
                                    {
                                        sectionEntries.Add(xe);
                                    }
                                }
                            }
                            catch (Exception ex)
                            {
                                _ctx.Error($"Error parsing /XRefStm at {xstmOffset}: {ex.Message}");
                            }
                        }
                    }

                    sections.Add(sectionEntries);

                    if (!dict.TryGetValue<PdfNumber>(PdfName.Prev, out var prevOffsetNum))
                    {
                        break;
                    }
                    long prevOffset = prevOffsetNum;
                    if (prevOffset < 0 || prevOffset >= source.TotalBytes)
                    {
                        throw new PdfLexerException($"Invalid /Prev xref offset {prevOffset} (document size {source.TotalBytes}).");
                    }
                    nextOffset = prevOffset;
                }
                else if (result == PdfTokenType.NumericObj)
                {
                    var dict = ParseXRefStream(ref scanner, nextOffset, sectionEntries);
                    if (original == null)
                    {
                        original = dict;
                    }
                    else
                    {
                        foreach (var item in dict)
                        {
                            if (!original.ContainsKey(item.Key))
                            {
                                original[item.Key] = item.Value;
                            }
                        }
                    }

                    sections.Add(sectionEntries);

                    var oss = dict.GetOptionalValue<PdfNumber>(PdfName.Prev);
                    if (oss == null)
                    {
                        break;
                    }
                    long prevOffset = oss;
                    if (prevOffset < 0 || prevOffset >= source.TotalBytes)
                    {
                        throw new PdfLexerException($"Invalid /Prev xref offset {prevOffset} (document size {source.TotalBytes}).");
                    }
                    nextOffset = prevOffset;
                }
                else
                {
                    throw new PdfLexerException("Invalid token found at xref offset: " + result);
                }
            }
            finally
            {
                pipe.Complete();
            }
        }

        if (sections.Count == 1)
        {
            return (sections[0], original ?? new PdfDictionary());
        }

        int totalCount = 0;
        for (int s = 0; s < sections.Count; s++)
        {
            totalCount += sections[s].Count;
        }
        var entries = new List<XRefEntry>(totalCount);
        for (int s = sections.Count - 1; s >= 0; s--)
        {
            entries.AddRange(sections[s]);
        }
        return (entries, original ?? new PdfDictionary());

        void ReadXRefStreamAt(long offset, List<XRefEntry> targetEntries, bool mergeTrailer)
        {
            using var xStream = source.GetStream(_ctx, offset);
            var xPipe = _ctx.Options.CreateReader(xStream);
            try
            {
                var xScanner = new PipeScanner(_ctx, xPipe, Eagerness.FullEager);
                if (xScanner.Peek() != PdfTokenType.NumericObj)
                {
                    throw new PdfLexerException($"Token that /XRefStm entry pointed to at {offset} was not numeric.");
                }
                var dict = ParseXRefStream(ref xScanner, offset, targetEntries);
                if (mergeTrailer && original != null)
                {
                    foreach (var item in dict)
                    {
                        if (!original.ContainsKey(item.Key))
                        {
                            original[item.Key] = item.Value;
                        }
                    }
                }
            }
            finally
            {
                xPipe.Complete();
            }
        }

        PdfDictionary ParseXRefStream(ref PipeScanner scanner, long streamObjStart, List<XRefEntry> targetEntries)
        {
            var on = scanner.GetCurrentObject().GetAs<PdfNumber>(); // objnum
            var gen = scanner.GetCurrentObject().GetAs<PdfNumber>(); // gen
            scanner.SkipCurrent(); // obj

            var xref = new XRef(on, gen);

            var dt = scanner.Peek();
            if (dt != PdfTokenType.DictionaryStart)
            {
                throw new PdfLexerException("Xref offset pointed to object that was not dictionary.");
            }

            var dict = scanner.GetCurrentObject().GetAs<PdfDictionary>();

            var nxt = scanner.Peek();
            if (nxt != PdfTokenType.StartStream)
            {
                throw new PdfLexerException("Xref offset pointed to dictionary that did not have stream.");
            }
            scanner.SkipCurrent();

            var len = dict.GetRequiredValue<PdfNumber>(PdfName.Length);
            if ((int)len < 0)
            {
                throw new PdfLexerException($"Invalid negative XRef stream /Length: {(int)len}");
            }

            PdfStreamContents contents = new PdfExistingStreamContents(source, streamObjStart + scanner.GetOffset(), len, xref.GetId());
            contents.Filters = dict.GetOptionalValue<IPdfObject>(PdfName.Filter);
            contents.DecodeParams = dict.GetOptionalValue<IPdfObject>(PdfName.DecodeParms);
            var str = new PdfStream(dict, contents);
            var data = str.Contents.GetDecodedData();

            var index = dict.GetOptionalValue<PdfArray>(PdfName.Index);
            AddEntries(data, dict.GetRequiredValue<PdfArray>(PdfName.W), index, targetEntries);
            return dict;
        }
    }

    private void AddXRefStream(PdfStream stream, List<XRefEntry> entries)
    {
        var data = stream.Contents.GetDecodedData();
        var index = stream.Dictionary.GetOptionalValue<PdfArray>(PdfName.Index);
        AddEntries(data, stream.Dictionary.GetRequiredValue<PdfArray>(PdfName.W), index, entries);
    }

    private void AddEntries(Span<byte> xd, PdfArray w, PdfArray? index, List<XRefEntry> entries)
    {
        if (w.Count < 3)
        {
            throw new PdfLexerException("XRef stream /W array must have at least 3 elements.");
        }
        int l1 = w[0].GetAs<PdfNumber>();
        int l2 = w[1].GetAs<PdfNumber>();
        int l3 = w[2].GetAs<PdfNumber>();
        if (l1 < 0 || l1 > 8 || l2 < 0 || l2 > 8 || l3 < 0 || l3 > 8)
        {
            throw new PdfLexerException($"Invalid XRef stream /W widths: [{l1} {l2} {l3}]");
        }
        var lt = l1 + l2 + l3;
        if (lt == 0)
        {
            throw new PdfLexerException("XRef stream /W widths cannot all be zero.");
        }
        var recCount = xd.Length / lt;
        var total = 0;

        if (index == null)
        {
            ProcessSection(xd, l1, l2, l3, lt, recCount, entries, ref total, 0, recCount);
        }
        else
        {
            for (int p = 0; p + 1 < index.Count && total < recCount; p += 2)
            {
                int sectionObjectStart = (int)index[p].GetAs<PdfNumber>();
                int sectionCount = (int)index[p + 1].GetAs<PdfNumber>();
                if (sectionCount < 0)
                {
                    throw new PdfLexerException($"Invalid negative XRef /Index section count: {sectionCount}");
                }
                if (sectionCount == 0)
                {
                    continue;
                }
                ProcessSection(xd, l1, l2, l3, lt, recCount, entries, ref total, sectionObjectStart, sectionCount);
            }
        }

        static void ProcessSection(Span<byte> xd, int l1, int l2, int l3, int lt, int recCount, List<XRefEntry> entries, ref int total, int sectionObjectStart, int sectionCount)
        {
            int toRead = Math.Min(sectionCount, recCount - total);
            for (var i = 0; i < toRead; i++)
            {
                var os = lt * total;
                long f1t = l1 == 0 ? 1 : 0;
                for (var b = 0; b < l1; b++)
                {
                    f1t = (f1t << 8) | xd[os + b];
                }
                long f2t = 0;
                for (var b = 0; b < l2; b++)
                {
                    f2t = (f2t << 8) | xd[os + l1 + b];
                }
                long f3t = 0;
                for (var b = 0; b < l3; b++)
                {
                    f3t = (f3t << 8) | xd[os + l1 + l2 + b];
                }
                switch (f1t)
                {
                    case 0:
                        entries.Add(new XRefEntry
                        {
                            IsFree = true,
                            Type = XRefType.Normal,
                            Reference = new XRef
                            {
                                ObjectNumber = sectionObjectStart + i,
                                Generation = (int)f3t
                            }
                        });
                        break;
                    case 1:
                        entries.Add(new XRefEntry
                        {
                            IsFree = false,
                            Type = XRefType.Normal,
                            Offset = f2t,
                            Reference = new XRef
                            {
                                ObjectNumber = sectionObjectStart + i,
                                Generation = (int)f3t
                            }
                        });
                        break;
                    case 2:
                        entries.Add(new XRefEntry
                        {
                            IsFree = false,
                            Type = XRefType.Compressed,
                            ObjectStreamNumber = (int)f2t,
                            ObjectIndex = (int)f3t,
                            Reference = new XRef
                            {
                                ObjectNumber = sectionObjectStart + i,
                                Generation = 0
                            }
                        });
                        break;
                    default:
                        // ignore... will turn into null object by spec
                        break;
                }

                total++;
            }
        }
    }


    internal List<XRefEntry> GetEntries(ReadOnlySpan<byte> data, List<XRefEntry> entries)
    {
        var i = 0;
        while (data.Length > i)
        {
            var info = GetSectionHeader(data, ref i);
            GetSection(info.firtObjectNum, info.totalCount, entries, data, ref i);
            CommonUtil.SkipWhiteSpace(data, ref i);
        }

        return entries;
    }

    private (int firtObjectNum, int totalCount) GetSectionHeader(ReadOnlySpan<byte> data, ref int position)
    {
        var first = PdfSpanLexer.TryReadNextToken(data, out var type, position, out var length);
        if (first == -1 || type != PdfTokenType.NumericObj)
        {
            throw CommonUtil.DisplayDataErrorException(data, position, "Bad xref header entry");
        }
        var num1 = _ctx.NumberParser.Parse(data, first, length);

        var second = PdfSpanLexer.TryReadNextToken(data, out type, first + length, out length);
        if (second == -1 || type != PdfTokenType.NumericObj)
        {
            throw CommonUtil.DisplayDataErrorException(data, position, "Bad xref header entry");
        }

        var num2 = _ctx.NumberParser.Parse(data, second, length);

        position = second + length;
        return (num1, num2);
    }

    private void GetSection(int firtObjectNum, int totalCount, List<XRefEntry> entries, ReadOnlySpan<byte> data, ref int position)
    {
        for (var i = 0; i < totalCount; i++)
        {
            var entry = GetSingleEntry(data, firtObjectNum + i, position, out int nextPos);
            position = nextPos;
            entries.Add(entry);
        }
    }

    private XRefEntry GetSingleEntry(ReadOnlySpan<byte> data, int objectNumber, int startPos, out int nextPos)
    {
        var first = PdfSpanLexer.TryReadNextToken(data, out var type, startPos, out var length);
        if (first == -1 || type != PdfTokenType.NumericObj)
        {
            throw CommonUtil.DisplayDataErrorException(data, startPos, "Bad xref entry");
        }
        var num1 = _ctx.NumberParser.Parse(data, first, length);

        var second = PdfSpanLexer.TryReadNextToken(data, out type, first + length, out length);
        if (second == -1 || type != PdfTokenType.NumericObj)
        {
            throw CommonUtil.DisplayDataErrorException(data, startPos, "Bad xref entry");
        }
        var num2 = _ctx.NumberParser.Parse(data, second, length);

        var pos = second + length;
        CommonUtil.SkipWhiteSpace(data, ref pos);
        if (pos >= data.Length)
        {
            throw CommonUtil.DisplayDataErrorException(data, startPos, "Truncated xref entry");
        }

        bool isFree = false;
        var b = data[pos];
        if (b == (byte)'f')
        {
            isFree = true;
        }
        else if (b == (byte)'n')
        {
            isFree = false;
        }
        else
        {
            throw CommonUtil.DisplayDataErrorException(data, startPos, "Bad xref entry");
        }

        long offset;
        if (num1 is PdfLongNumber ln)
        {
            offset = ln.Value;
        }
        else if (num1 is PdfIntNumber i1)
        {
            offset = i1.Value;
        }
        else
        {
            throw CommonUtil.DisplayDataErrorException(data, startPos, "Bad xref entry, offset not integer");
        }

        int gen;
        if (num2 is PdfIntNumber intNum)
        {
            gen = intNum.Value;
        }
        else if (num2 is PdfLongNumber lg)
        {
            gen = (int)lg.Value;
        }
        else
        {
            throw CommonUtil.DisplayDataErrorException(data, startPos, "Bad xref entry, generation not integer");
        }

        nextPos = pos + 1;
        CommonUtil.SkipWhiteSpace(data, ref nextPos);

        return new XRefEntry
        {
            Offset = offset,
            Reference = new XRef(objectNumber, gen),
            IsFree = isFree
        };
    }
}


