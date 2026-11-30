#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using PdfLexer.Content;
using PdfLexer.IO;
using PdfLexer.Lexing;
using PdfLexer.Parsers;
using PdfLexer.Parsers.Nested;
using PdfLexer.Parsers.Structure;
using PdfLexer.Serializers;
using Xunit;

namespace PdfLexer.Tests;

public class XRefAndParsingCorrectnessTests
{
    private static byte[] FlateCompress(byte[] data)
    {
        using var ms = new MemoryStream();
        ms.WriteByte(0x78);
        ms.WriteByte(0x9C);
        using (var ds = new DeflateStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            ds.Write(data, 0, data.Length);
        uint s1 = 1, s2 = 0;
        foreach (byte b in data) { s1 = (s1 + b) % 65521; s2 = (s2 + s1) % 65521; }
        uint ad = (s2 << 16) | s1;
        ms.WriteByte((byte)(ad >> 24)); ms.WriteByte((byte)(ad >> 16));
        ms.WriteByte((byte)(ad >> 8)); ms.WriteByte((byte)ad);
        return ms.ToArray();
    }

    private static byte[] BuildPdfWithXRefStream(
        List<(int type, long f2, int f3)> entries,
        int[] widths,
        int[]? index = null,
        string? obj1Body = null,
        string? obj2Body = null,
        string? obj3Body = null)
    {
        var ms = new MemoryStream();
        void WriteAscii(string s) => ms.Write(Encoding.ASCII.GetBytes(s));

        WriteAscii("%PDF-1.5\n");
        var offsets = new Dictionary<int, long>();

        void AddObj(int num, string body)
        {
            offsets[num] = ms.Position;
            WriteAscii($"{num} 0 obj\n{body}\nendobj\n");
        }

        AddObj(1, obj1Body ?? "<< /Type /Catalog /Pages 2 0 R >>");
        AddObj(2, obj2Body ?? "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        AddObj(3, obj3Body ?? "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >>");

        long xrefOffset = ms.Position;
        int xrefObjNum = 4;
        offsets[xrefObjNum] = xrefOffset;

        // Build raw binary xref stream using real offsets if entries didn't override them
        using var xraw = new MemoryStream();
        foreach (var (t, f2, f3) in entries)
        {
            long val2 = ((t == 1 || widths[0] == 0) && f2 < 0 && offsets.TryGetValue((int)(-f2), out var off)) ? off : f2;
            WriteBigEndian(xraw, t, widths[0]);
            WriteBigEndian(xraw, val2, widths[1]);
            WriteBigEndian(xraw, f3, widths[2]);
        }
        var rawBytes = xraw.ToArray();
        var wStr = $"[{widths[0]} {widths[1]} {widths[2]}]";
        var idxStr = index != null ? "/Index [" + string.Join(" ", index) + "] " : "";
        int size = index != null ? 5 : entries.Count;
        WriteAscii($"{xrefObjNum} 0 obj\n<< /Type /XRef /Size {size} /Root 1 0 R /W {wStr} {idxStr}/Length {rawBytes.Length} >>\nstream\n");
        ms.Write(rawBytes, 0, rawBytes.Length);
        WriteAscii($"\nendstream\nendobj\nstartxref\n{xrefOffset}\n%%EOF\n");
        return ms.ToArray();

        static void WriteBigEndian(Stream s, long val, int byteWidth)
        {
            for (int b = byteWidth - 1; b >= 0; b--)
            {
                s.WriteByte((byte)((val >> (b * 8)) & 0xFF));
            }
        }
    }

    [Fact]
    public void XRefStream_W0Zero_DefaultsToType1_And_LongOffsets_And_Type0FreeObjectNumber()
    {
        // /W [0 4 0]: type field omitted -> must default to type 1 (in-use)
        var bytes = BuildPdfWithXRefStream(
            entries: new List<(int, long, int)>
            {
                (0, -1, 0), // entry for obj 1 -> placeholder -1 resolves to offset of obj 1
                (0, -2, 0),
                (0, -3, 0),
            },
            widths: new[] { 0, 4, 0 },
            index: new[] { 1, 3 });

        using (var doc = PdfDocument.Open(bytes))
        {
            Assert.Single(doc.Pages);
            Assert.False(doc.XrefEntries[XRef.GetId(1, 0)].IsFree);
        }

        // /W [1 5 1] with >= 2GB offset (0x8000_0005) widens cleanly as long,
        // and type-0 free entry uses sectionStart + i rather than f2 (next-free pointer 99).
        var xrefStreamData = new byte[2 * 7];
        // entry 0 (obj 10): type=0, f2=99 (next-free obj), f3=1 (gen)
        xrefStreamData[0] = 0;
        xrefStreamData[5] = 99;
        xrefStreamData[6] = 1;
        // entry 1 (obj 11): type=1, f2=0x00_8000_0005 (2GB + 5), f3=0
        xrefStreamData[7] = 1;
        xrefStreamData[8] = 0x00;
        xrefStreamData[9] = 0x80;
        xrefStreamData[10] = 0x00;
        xrefStreamData[11] = 0x00;
        xrefStreamData[12] = 0x05;
        xrefStreamData[13] = 0;

        var ctx = new ParsingContext();
        var parser = new XRefParser(ctx);
        var dict = new PdfDictionary
        {
            [PdfName.W] = new PdfArray { new PdfIntNumber(1), new PdfIntNumber(5), new PdfIntNumber(1) },
            [PdfName.Index] = new PdfArray { new PdfIntNumber(10), new PdfIntNumber(2) },
        };
        var results = new List<XRefEntry>();
        var method = typeof(XRefParser).GetMethod("AddEntries", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        // Invoke via Memory-backed AddXRefStream to pass Span<byte>
        var xstream = new PdfStream(dict, new PdfByteArrayStreamContents(xrefStreamData));
        typeof(XRefParser).GetMethod("AddXRefStream", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(parser, new object[] { xstream, results });

        Assert.Equal(2, results.Count);
        Assert.True(results[0].IsFree);
        Assert.Equal(10, results[0].Reference.ObjectNumber); // NOT 99!
        Assert.Equal(1, results[0].Reference.Generation);
        Assert.False(results[1].IsFree);
        Assert.Equal(11, results[1].Reference.ObjectNumber);
        Assert.Equal(0x80000005L, results[1].Offset);
    }

    [Fact]
    public void XRefStream_IndexEdgeCases_And_ZeroWidths_Handled()
    {
        // Zero count section [1 0 1 3] must not infinite loop; short/excess /Index terminates cleanly
        var bytesZeroCount = BuildPdfWithXRefStream(
            entries: new List<(int, long, int)>
            {
                (1, -1, 0),
                (1, -2, 0),
                (1, -3, 0),
            },
            widths: new[] { 1, 4, 1 },
            index: new[] { 99, 0, 1, 3, 50, 100 }); // 0-count skipped, excess clamped safely

        using (var doc = PdfDocument.Open(bytesZeroCount))
        {
            Assert.Single(doc.Pages);
        }

        // /W [0 0 0] throws PdfLexerException (no DivideByZeroException)
        var parser = new XRefParser(new ParsingContext());
        var xstream = new PdfStream(
            new PdfDictionary { [PdfName.W] = new PdfArray { PdfCommonNumbers.Zero, PdfCommonNumbers.Zero, PdfCommonNumbers.Zero } },
            new PdfByteArrayStreamContents(new byte[4]));
        var ex = Assert.Throws<System.Reflection.TargetInvocationException>(() =>
            typeof(XRefParser).GetMethod("AddXRefStream", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .Invoke(parser, new object[] { xstream, new List<XRefEntry>() }));
        Assert.IsType<PdfLexerException>(ex.InnerException);
    }

    [Fact]
    public void XRef_HybridXRefStm_LastStartXref_FreeShadowing_EmptyUpdateRefs_And_Non10DigitOffsets()
    {
        // 1. Compressed object 5 stored inside ObjStm 4 referenced by /XRefStm in a hybrid trailer,
        // plus two startxref markers within last 1024 bytes (real one is last),
        // plus non-10-digit xref offset on earlier test.
        var objStmBody = Encoding.ASCII.GetBytes("5 0 << /Type /Catalog /Pages 2 0 R >>");
        var ms = new MemoryStream();
        void W(string s) => ms.Write(Encoding.ASCII.GetBytes(s));
        W("%PDF-1.5\n");
        W("% startxref 999999\n"); // earlier bogus startxref inside last 1024 bytes

        long off2 = ms.Position;
        W("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");
        long off3 = ms.Position;
        W("3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 120 120] >>\nendobj\n");
        long off4 = ms.Position;
        W($"4 0 obj\n<< /Type /ObjStm /N 1 /First 4 /Length {objStmBody.Length} >>\nstream\n");
        ms.Write(objStmBody, 0, objStmBody.Length);
        W("\nendstream\nendobj\n");

        // Build XRefStm containing obj 5 compressed inside obj 4 index 0
        long xstmOffset = ms.Position;
        byte[] xstmRaw = { 2, 0, 0, 0, 4, 0 }; // type=2, objStm=4, index=0 with W=[1 4 1]
        W($"6 0 obj\n<< /Type /XRef /Size 7 /W [1 4 1] /Index [5 1] /Length {xstmRaw.Length} >>\nstream\n");
        ms.Write(xstmRaw, 0, xstmRaw.Length);
        W("\nendstream\nendobj\n");

        long xrefOffset = ms.Position;
        // Also verify non-10-digit offsets (`off2` without zero-padding to 10 digits) parse cleanly!
        W("xref\n0 1\n0000000000 65535 f \n");
        W($"2 3\n{off2} 0 n \n{off3} 0 n \n{off4} 0 n \n");
        W($"trailer\n<< /Size 7 /Root 5 0 R /XRefStm {xstmOffset} >>\nstartxref\n{xrefOffset}\n%%EOF\n");

        using (var doc = PdfDocument.Open(ms.ToArray()))
        {
            Assert.Single(doc.Pages);
            Assert.Equal(120, (double)doc.Pages[0].MediaBox.URx);
        }

        // 2. Incremental free entry 5 1 f shadows 5 0 n
        var ms2 = new MemoryStream();
        void W2(string s) => ms2.Write(Encoding.ASCII.GetBytes(s));
        W2("%PDF-1.4\n");
        long p1 = ms2.Position; W2("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        long p2 = ms2.Position; W2("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");
        long p3 = ms2.Position; W2("3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >>\nendobj\n");
        long p5 = ms2.Position; W2("5 0 obj\n(old value)\nendobj\n");
        long x1 = ms2.Position;
        W2($"xref\n0 6\n0000000000 65535 f \n{p1:D10} 00000 n \n{p2:D10} 00000 n \n{p3:D10} 00000 n \n0000000000 65535 f \n{p5:D10} 00000 n \n");
        W2("trailer\n<< /Size 6 /Root 1 0 R >>\n");
        long x2 = ms2.Position;
        W2("xref\n5 1\n0000000000 00001 f \n");
        W2($"trailer\n<< /Size 6 /Root 1 0 R /Prev {x1} >>\nstartxref\n{x2}\n%%EOF\n");

        using (var doc2 = PdfDocument.Open(ms2.ToArray()))
        {
            Assert.False(doc2.XrefEntries.ContainsKey(XRef.GetId(5, 0)));
            Assert.Same(PdfNull.Value, ParsingContext.Current.GetIndirectObject(doc2, XRef.GetId(5, 0)));
        }

        // 3. Empty UpdateRefs (all free entries) must not crash on ordered[^1]
        var ms3 = new MemoryStream();
        void W3(string s) => ms3.Write(Encoding.ASCII.GetBytes(s));
        W3("%PDF-1.4\n");
        long x3 = ms3.Position;
        W3("xref\n0 2\n0000000000 65535 f \n0000000000 65535 f \ntrailer\n<< /Size 2 >>\nstartxref\n" + x3 + "\n%%EOF\n");
        var ctx3 = new ParsingContext();
        using var ds3 = new InMemoryDataSource(PdfDocument.Create(), ms3.ToArray());
        var (xr3, _) = ctx3.XRefParser.LoadCrossReferences(ds3);
        Assert.Equal(2, xr3.Count);
    }

    [Fact]
    public void Saving_StripsXRefStreamKeys_And_ParsesVersionInvariantCulture()
    {
        var bytes = BuildPdfWithXRefStream(
            entries: new List<(int, long, int)>
            {
                (0, 0, 65535),
                (1, -1, 0),
                (1, -2, 0),
                (1, -3, 0),
            },
            widths: new[] { 1, 4, 1 },
            obj1Body: "<< /Type /Catalog /Version /1.7 /Pages 2 0 R >>");

        var prevCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            using var doc = PdfDocument.Open(bytes);
            Assert.Equal(1.7m, doc.PdfVersion);

            // PdfDocument.Save() strips /Type, /W, /Index from trailer
            var saved = doc.Save();
            using (var reopened = PdfDocument.Open(saved))
            {
                Assert.False(reopened.Trailer.ContainsKey(PdfName.TypeName));
                Assert.False(reopened.Trailer.ContainsKey(PdfName.W));
                Assert.False(reopened.Trailer.ContainsKey(PdfName.Index));
                Assert.Single(reopened.Pages);
            }

            // StreamingWriter.Complete also strips /Type, /W, /Index
            using var swMs = new MemoryStream();
            using (var sw = new StreamingWriter(swMs, false, false, disposeOnComplete: false))
            {
                foreach (var page in doc.Pages) sw.AddPage(page);
                sw.Complete(doc.Trailer.CloneShallow(), doc.Catalog.CloneShallow());
            }
            using (var reopenedSw = PdfDocument.Open(swMs.ToArray()))
            {
                Assert.False(reopenedSw.Trailer.ContainsKey(PdfName.TypeName));
                Assert.False(reopenedSw.Trailer.ContainsKey(PdfName.W));
                Assert.False(reopenedSw.Trailer.ContainsKey(PdfName.Index));
                Assert.Single(reopenedSw.Pages);
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = prevCulture;
        }
    }

    [Fact]
    public void StringParser_And_Serializer_Fixes()
    {
        var sp = new StringParser(new ParsingContext());

        // AdvancePastStringLiteralLong with escaped + nested parens
        foreach (var s in new[] { @"(\((hello))", @"((a\)b))", @"(a(\()b)" })
        {
            var data = Encoding.ASCII.GetBytes(s + " extra");
            int idx = 0;
            Assert.True(StringParser.AdvancePastStringLiteralLong(data, ref idx));
            Assert.Equal(s.Length, idx);
        }

        // 1-digit octal escape
        Assert.Equal("\0x", sp.Parse(Encoding.ASCII.GetBytes(@"(\0x)")).Value);
        Assert.Equal("\u0001a", sp.Parse(Encoding.ASCII.GetBytes(@"(\1a)")).Value);

        // AdvancePastString after earlier '>'
        var twoHex = Encoding.ASCII.GetBytes("<41> <4243>");
        int pos = 5;
        Assert.True(StringParser.AdvancePastString(twoHex, ref pos));
        Assert.Equal(twoHex.Length, pos);

        // Hex string errors on unterminated / invalid chars
        var errCtx = new ParsingContext(new ParsingOptions { ThrowOnErrors = true });
        var spErr = new StringParser(errCtx);
        Assert.Throws<PdfLexerException>(() => spErr.Parse(Encoding.ASCII.GetBytes("<4142")));
        Assert.Throws<PdfLexerException>(() => spErr.Parse(Encoding.ASCII.GetBytes("<4Z>")));

        // Binary 0xFE 0xFF with odd trailing byte preserves exact RawBytes and round-trips
        var rawBinary = new byte[] { 0xFE, 0xFF, 0x00, 0x41, 0xD8, 0x00, 0x42 }; // odd length + unpaired surrogate
        var hexBytes = Encoding.ASCII.GetBytes("<" + BitConverter.ToString(rawBinary).Replace("-", "") + ">");
        var parsedBin = sp.Parse(hexBytes);
        Assert.Equal(rawBinary, parsedBin.GetRawBytes());
        var serialized = new MemoryStream();
        new StringSerializer().WriteToStream(parsedBin, serialized);
        Assert.Equal(Encoding.ASCII.GetString(hexBytes), Encoding.ASCII.GetString(serialized.ToArray()));
    }

    [Fact]
    public void NameParser_Cache_Serializer_And_PdfName_Fixes()
    {
        var ctx = new ParsingContext(new ParsingOptions { ThrowOnErrors = true, CacheNames = true });
        var np = new NameParser(ctx);

        // 1-byte #XX names
        Assert.Equal(" ", np.Parse(Encoding.ASCII.GetBytes("/#20")).Value);
        Assert.Equal("/", np.Parse(Encoding.ASCII.GetBytes("/#2F")).Value);
        Assert.Equal("A", np.Parse(Encoding.ASCII.GetBytes("/#41")).Value);

        // Invalid hex
        Assert.Throws<PdfLexerException>(() => np.Parse(Encoding.ASCII.GetBytes("/#4Z")));

        // Empty name serializes as '/' and (PdfName)"" does not crash
        PdfName? emptyFromStr = "";
        Assert.Equal("", emptyFromStr!.Value);
        var ms = new MemoryStream();
        new NameSerializer().WriteToStream(new PdfName(""), ms);
        Assert.Equal("/", Encoding.ASCII.GetString(ms.ToArray()));

        // Control chars (< 0x21) & high bytes (> 0x7E) escape cleanly and cache doesn't bypass escaping
        var ctrlParsed = np.Parse(new byte[] { (byte)'/', 0x01, 0x7F, 0x80 });
        var ms2 = new MemoryStream();
        new NameSerializer().WriteToStream(ctrlParsed, ms2);
        Assert.Equal("/#01#7F#80", Encoding.ASCII.GetString(ms2.ToArray()));
    }

    [Fact]
    public void CoreObjects_Dictionary_Number_Array_Stream_Decimal_Scanner_NestedParser_Fixes()
    {
        // PdfDictionary null overwrite + Set modified
        var dict = new PdfDictionary { [PdfName.Resources] = PdfNull.Value };
        var res = dict.GetOrCreateValue<PdfDictionary>(PdfName.Resources);
        Assert.Same(res, dict[PdfName.Resources]);
        var arrVal = new PdfArray();
        dict[PdfName.Kids] = PdfNull.Value;
        Assert.Same(arrVal, dict.GetOrSetValue(PdfName.Kids, arrVal));

        var cleanDict = new PdfDictionary { DictionaryModified = false };
        Assert.False(cleanDict.IsModified);
        cleanDict.Set(PdfName.TypeName, PdfName.Page);
        Assert.True(cleanDict.IsModified);

        // PdfDoubleNumber / PdfDecimalNumber Equals(object?)
        object d1 = new PdfDoubleNumber(2.5);
        object d2 = new PdfDoubleNumber(2.5);
        Assert.True(d1.Equals(d2));
        Assert.False(d1.Equals(new PdfLongNumber(2)));
        object m1 = new PdfDecimalNumber(2.5m);
        object m2 = new PdfDecimalNumber(2.5m);
        Assert.True(m1.Equals(m2));
        Assert.False(m1.Equals(new PdfLongNumber(2)));

        // Parsed PdfArray and PdfStream start with IsModified == false
        var docBytes = BuildPdfWithXRefStream(
            new List<(int, long, int)> { (1, -1, 0), (1, -2, 0), (1, -3, 0), (1, -4, 0) },
            new[] { 1, 4, 1 },
            index: new[] { 1, 4 });
        // Add an actual stream object cleanly via minimal PDF
        var sb = new StringBuilder();
        sb.Append("%PDF-1.4\n1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        sb.Append("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");
        sb.Append("3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents 4 0 R >>\nendobj\n");
        sb.Append("4 0 obj\n<< /Length 3 >>\nstream\nq Q\nendstream\nendobj\ntrailer\n<< /Root 1 0 R >>\nstartxref\n0\n%%EOF\n");
        using (var doc = PdfDocument.Open(Encoding.ASCII.GetBytes(sb.ToString())))
        {
            var mb = doc.Pages[0].NativeObject.Get<PdfArray>(PdfName.MediaBox)!;
            Assert.False(mb.IsModified);
            var cs = doc.Pages[0].NativeObject.Get<PdfStream>(PdfName.Contents)!;
            Assert.False(cs.IsModified);
        }

        // DecimalParser out-of-range fallback & +./-.
        var dp = new DecimalParser(new ParsingContext());
        Assert.Equal(0m, dp.Parse(Encoding.ASCII.GetBytes("+.")).GetAs<PdfDecimalNumber>().Value);
        Assert.Equal(0m, dp.Parse(Encoding.ASCII.GetBytes("-.")).GetAs<PdfDecimalNumber>().Value);
        var bigNum = dp.Parse(Encoding.ASCII.GetBytes("999999999999999999999999999999.5"));
        Assert.IsType<PdfDoubleNumber>(bigNum);

        // Scanner.TryFindEndStream at Position 0 & standalone \r & respecting minPosition
        var sdata = Encoding.ASCII.GetBytes("endstream\rabc\rendstream");
        var sc0 = new Scanner(new ParsingContext(), sdata, 0);
        sc0.Position = 0;
        Assert.True(sc0.TryFindEndStream(0));
        Assert.Equal(0, sc0.Position);

        var sdataCr = Encoding.ASCII.GetBytes("abc\rendstream");
        var scCr = new Scanner(new ParsingContext(), sdataCr, 4);
        Assert.True(scCr.TryFindEndStream(4));
        Assert.Equal(4, scCr.Position); // never backs up past minPosition = 4

        // NestedParser repair sets itemEnd cleanly
        var npCtx = new ParsingContext();
        var malformedDictBytes = Encoding.ASCII.GetBytes("<< /A 1");
        var parsedRepaired = npCtx.NestedParser.ParseNestedItem(null, malformedDictBytes, 0, out int itemEnd);
        Assert.Equal(malformedDictBytes.Length, itemEnd);
        Assert.IsType<PdfDictionary>(parsedRepaired);
        Assert.Equal(1, (int)parsedRepaired.GetAs<PdfDictionary>().GetRequiredValue<PdfIntNumber>("A"));
    }

    [Fact]
    public void XRef_IncrementalMismatchedGenNonFreePreserved_And_NameParser_BareHashPreservedWhenLenient()
    {
        // 1. Incremental non-free 5 0 n after 5 1 n must not delete 5 1 n (e.g. PSPDFKit incremental updates),
        //    whereas a newer free entry 5 2 f shadows both 5 1 and 5 0.
        var ms = new MemoryStream();
        void W(string s) => ms.Write(Encoding.ASCII.GetBytes(s));
        W("%PDF-1.4\n");
        long p1 = ms.Position; W("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        long p2 = ms.Position; W("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 /TestRef 5 1 R >>\nendobj\n");
        long p3 = ms.Position; W("3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >>\nendobj\n");
        long p5g1 = ms.Position; W("5 1 obj\n(gen1 value)\nendobj\n");
        long x1 = ms.Position;
        W($"xref\n0 6\n0000000000 65535 f \n{p1:D10} 00000 n \n{p2:D10} 00000 n \n{p3:D10} 00000 n \n0000000000 65535 f \n{p5g1:D10} 00001 n \n");
        W("trailer\n<< /Size 6 /Root 1 0 R >>\n");

        long p5g0 = ms.Position; W("5 0 obj\n(gen0 value)\nendobj\n");
        long x2 = ms.Position;
        W($"xref\n5 1\n{p5g0:D10} 00000 n \n");
        W($"trailer\n<< /Size 6 /Root 1 0 R /Prev {x1} >>\n");
        long lenBeforeEof = ms.Length;
        W($"startxref\n{x2}\n%%EOF\n");

        using (var doc = PdfDocument.Open(ms.ToArray()))
        {
            Assert.Equal("gen1 value", ParsingContext.Current.GetIndirectObject(doc, XRef.GetId(5, 1)).GetAs<PdfString>().Value);
            Assert.Equal("gen0 value", ParsingContext.Current.GetIndirectObject(doc, XRef.GetId(5, 0)).GetAs<PdfString>().Value);
        }

        // Now append a free entry 5 2 f on top of both 5 0 n and 5 1 n -> must shadow both
        ms.SetLength(lenBeforeEof);
        ms.Position = lenBeforeEof;
        long x3 = ms.Position;
        W("xref\n5 1\n0000000000 00002 f \n");
        W($"trailer\n<< /Size 6 /Root 1 0 R /Prev {x2} >>\nstartxref\n{x3}\n%%EOF\n");

        using (var docShadowed = PdfDocument.Open(ms.ToArray()))
        {
            Assert.False(docShadowed.XrefEntries.ContainsKey(XRef.GetId(5, 1)));
            Assert.False(docShadowed.XrefEntries.ContainsKey(XRef.GetId(5, 0)));
            Assert.Same(PdfNull.Value, ParsingContext.Current.GetIndirectObject(docShadowed, XRef.GetId(5, 1)));
            Assert.Same(PdfNull.Value, ParsingContext.Current.GetIndirectObject(docShadowed, XRef.GetId(5, 0)));
        }

        // 2. Lenient NameParser preserves bare '#' and invalid '#XX' literals while recording errors
        var lenientCtx = new ParsingContext(new ParsingOptions { ThrowOnErrors = false, CacheNames = false });
        var np = new NameParser(lenientCtx);

        var bareHash = np.Parse(Encoding.ASCII.GetBytes("/#"));
        Assert.Equal("#", bareHash.Value);
        Assert.Single(lenientCtx.ParsingErrors);

        var ser = new MemoryStream();
        new NameSerializer().WriteToStream(bareHash, ser);
        Assert.Equal("/#23", Encoding.ASCII.GetString(ser.ToArray()));

        var badHex = np.Parse(Encoding.ASCII.GetBytes("/A#4Z"));
        Assert.Equal("A#4Z", badHex.Value);
        Assert.Equal(2, lenientCtx.ParsingErrors.Count);

        // Strict NameParser still throws PdfLexerException
        var strictNp = new NameParser(new ParsingContext(new ParsingOptions { ThrowOnErrors = true }));
        Assert.Throws<PdfLexerException>(() => strictNp.Parse(Encoding.ASCII.GetBytes("/#")));
    }

    [Fact]
    public void XRef_HybridMainFreeStubDoesNotShadowXRefStm_And_BadPrevFallsBackToRepair()
    {
        // 1. Hybrid PDF (ISO 32000-1 §7.5.8.4): main xref has `0000000000 65535 f` for compressed obj 5,
        //    while /XRefStm defines obj 5 as compressed inside ObjStm 4.
        var objStmBody = Encoding.ASCII.GetBytes("5 0 << /Type /Catalog /Pages 2 0 R >>");
        var ms = new MemoryStream();
        void W(string s) => ms.Write(Encoding.ASCII.GetBytes(s));
        W("%PDF-1.5\n");

        long off2 = ms.Position;
        W("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");
        long off3 = ms.Position;
        W("3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 150 150] >>\nendobj\n");
        long off4 = ms.Position;
        W($"4 0 obj\n<< /Type /ObjStm /N 1 /First 4 /Length {objStmBody.Length} >>\nstream\n");
        ms.Write(objStmBody, 0, objStmBody.Length);
        W("\nendstream\nendobj\n");

        long xstmOffset = ms.Position;
        byte[] xstmRaw = { 2, 0, 0, 0, 4, 0 }; // type=2, objStm=4, index=0
        W($"6 0 obj\n<< /Type /XRef /Size 7 /W [1 4 1] /Index [5 1] /Length {xstmRaw.Length} >>\nstream\n");
        ms.Write(xstmRaw, 0, xstmRaw.Length);
        W("\nendstream\nendobj\n");

        long xrefOffset = ms.Position;
        W("xref\n0 1\n0000000000 65535 f \n");
        W($"2 4\n{off2:D10} 00000 n \n{off3:D10} 00000 n \n{off4:D10} 00000 n \n0000000000 65535 f \n");
        W($"trailer\n<< /Size 7 /Root 5 0 R /XRefStm {xstmOffset} >>\nstartxref\n{xrefOffset}\n%%EOF\n");

        using (var doc = PdfDocument.Open(ms.ToArray()))
        {
            Assert.True(doc.XrefEntries.TryGetValue(XRef.GetId(5, 0), out var entry5));
            Assert.Equal(XRefType.Compressed, entry5!.Type);
            Assert.False(entry5.IsFree);
            Assert.Single(doc.Pages);
            Assert.Equal(150, (double)doc.Pages[0].MediaBox.URx);
        }

        // 2. Out-of-bounds /Prev triggers StructuralRepairs.BuildFromRawData fallback and recovers pages
        var msPrev = new MemoryStream();
        void Wp(string s) => msPrev.Write(Encoding.ASCII.GetBytes(s));
        Wp("%PDF-1.4\n");
        long po1 = msPrev.Position; Wp("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        long po2 = msPrev.Position; Wp("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");
        long po3 = msPrev.Position; Wp("3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>\nendobj\n");
        long px = msPrev.Position;
        Wp($"xref\n0 2\n0000000000 65535 f \n{po1:D10} 00000 n \n");
        Wp($"trailer\n<< /Size 4 /Root 1 0 R /Prev 9999999 >>\nstartxref\n{px}\n%%EOF\n");

        using (var docPrev = PdfDocument.Open(msPrev.ToArray()))
        {
            Assert.Single(docPrev.Pages);
            Assert.Equal(200, (double)docPrev.Pages[0].MediaBox.URx);
        }

        // 3. Structural keyword boundaries: obj0 / endobj2 / stream\x80 match while objbar / endobjx / streamfoo / Rfoo / R2 remain Unknown
        var spanCases = new[]
        {
            ("obj0 ", PdfTokenType.StartObj, 3),
            ("endobj2 ", PdfTokenType.EndObj, 6),
            ("objbar ", PdfTokenType.Unknown, 6),
            ("endobjx ", PdfTokenType.Unknown, 7),
            ("streamfoo ", PdfTokenType.Unknown, 9),
            ("Rfoo ", PdfTokenType.Unknown, 4),
            ("R2 ", PdfTokenType.Unknown, 1) // digit terminates unknown token in PdfSpanLexer, must still NOT be IndirectRef
        };
        foreach (var (text, expectedType, expectedLen) in spanCases)
        {
            var data = Encoding.ASCII.GetBytes(text);
            Assert.Equal(0, PdfSpanLexer.TryReadNextToken(data, out var t, out var len));
            Assert.Equal(expectedType, t);
            Assert.Equal(expectedLen, len);

            var rdr = new System.Buffers.SequenceReader<byte>(new System.Buffers.ReadOnlySequence<byte>(data));
            Assert.True(PdfSequenceLexer.TryReadNextToken(ref rdr, isCompleted: true, out var seqType, out _));
            Assert.Equal(expectedType, seqType);
        }

        var rawStreamBytes = new byte[] { (byte)'s', (byte)'t', (byte)'r', (byte)'e', (byte)'a', (byte)'m', 0x80, 0x9C, 0x03, 0x00 };
        Assert.Equal(0, PdfSpanLexer.TryReadNextToken(rawStreamBytes, out var st, out var slen));
        Assert.Equal(PdfTokenType.StartStream, st);
        Assert.Equal(6, slen);
        var sr = new System.Buffers.SequenceReader<byte>(new System.Buffers.ReadOnlySequence<byte>(rawStreamBytes));
        Assert.True(PdfSequenceLexer.TryReadNextToken(ref sr, isCompleted: true, out var seqSt, out _));
        Assert.Equal(PdfTokenType.StartStream, seqSt);
        Assert.Equal(6, sr.Consumed);
    }
}
