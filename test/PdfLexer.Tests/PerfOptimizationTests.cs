using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using PdfLexer.Content;
using PdfLexer.DOM;
using PdfLexer.Fonts;
using PdfLexer.Fonts.Files;
using PdfLexer.Parsers;
using PdfLexer.Parsers.Structure;
using PdfLexer.Serializers;
using Xunit;

namespace PdfLexer.Tests;

public class PerfOptimizationTests
{
    [Fact]
    public void CMapCompact_Handles_SingleChar_MultiByte_Surrogates_And_Precedence()
    {
        var cmapText = """
            /CIDInit /ProcSet findresource begin
            12 dict begin
            begincmap
            /CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def
            /CMapName /Test-UCS def
            /CMapType 2 def
            1 begincodespacerange
            <0000> <FFFF>
            endcodespacerange
            2 beginbfchar
            <0005> <0058>
            <0010> <0059>
            endbfchar
            3 beginbfrange
            <0000> <00FF> <0000>
            <D800> <D805> <D800>
            <0100> <0103> <D83DDE00>
            endbfrange
            1 beginbfchar
            <0005> <005A>
            endbfchar
            endcmap
            """;

        var ctx = new ParsingContext();
        var data = Encoding.ASCII.GetBytes(cmapText);
        var (ranges, glyphs, bfRanges, _, _, _) = CMapReader.ReadCMap(ctx, data);

        // Large bfranges remain compact instead of materializing 256+ entries
        Assert.Equal(3, bfRanges.Count);
        Assert.DoesNotContain((uint)0x0041, glyphs.Keys);
        // Earlier bfchar overridden by later bfrange (<0000>..<00FF>) -> removed from explicit glyphs
        Assert.DoesNotContain((uint)0x0010, glyphs.Keys);
        // Later bfchar overrides earlier bfrange -> kept in explicit glyphs as 'Z'
        Assert.True(glyphs.TryGetValue(0x0005, out var overG));
        Assert.Equal('Z', overG.Char);

        var bfMap = new BfRangeMap(bfRanges);
        Assert.True(bfMap.TryMap(0x0041, out var chA, out var mcA));
        Assert.Equal('A', chA);
        Assert.Null(mcA);

        Assert.True(bfMap.TryMap(0x0010, out var ch10, out _));
        Assert.Equal('\u0010', ch10);

        // Lone surrogate in single UTF-16BE code unit maps cleanly to U+FFFD
        Assert.True(bfMap.TryMap(0xD802, out var chSurr, out var mcSurr));
        Assert.Equal('\uFFFD', chSurr);
        Assert.Null(mcSurr);

        // Surrogate pair (4-byte multiChar) increments last byte properly
        Assert.True(bfMap.TryMap(0x0102, out _, out var mcEmoji));
        Assert.Equal("\U0001F602", mcEmoji);
    }

    [Fact]
    public void CMapCompact_Handles_CidRanges_And_Precedence()
    {
        var cmapText = """
            1 begincodespacerange
            <0000> <FFFF>
            endcodespacerange
            2 begincidchar
            <0002> 999
            <0020> 777
            endcidchar
            2 begincidrange
            <0010> <003F> 100
            <0025> <002A> 500
            endcidrange
            1 begincidchar
            <0026> 888
            endcidchar
            """;

        var ctx = new ParsingContext();
        var (ranges, _, _, cids, cidRanges, _) = CMapReader.ReadCMap(ctx, Encoding.ASCII.GetBytes(cmapText), skipGlyphs: true);
        var cmap = new CMap(ranges, cids, cidRanges);

        Assert.Equal(2, cidRanges.Count);
        Assert.True(cmap.HasMapping);
        // Unoverridden first cidchar
        Assert.Equal(999u, cmap.GetCID(0x0002));
        // Earlier cidchar overridden by first cidrange
        Assert.Equal(116u, cmap.GetCID(0x0020));
        // Second overlapping cidrange overrides first cidrange
        Assert.Equal(500u, cmap.GetCID(0x0025));
        // Final cidchar overrides second cidrange
        Assert.Equal(888u, cmap.GetCID(0x0026));
        // First cidrange outside overlap
        Assert.Equal(105u, cmap.GetCID(0x0015));
    }

    [Fact]
    public void BasicApi_FullTextExtraction_Matches_Expected_Content_And_Counts()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        string root = null;
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "PdfLexer.sln")))
            {
                root = dir.FullName;
                break;
            }
            dir = dir.Parent;
        }
        Assert.NotNull(root);
        var pdfPath = Path.Combine(root, "test", "pdfs", "pdfjs", "basicapi.pdf");

        using var doc = PdfDocument.Open(pdfPath);
        Assert.Equal(3, doc.Pages.Count);

        int totalChars = 0;
        var sb = new StringBuilder();
        foreach (var page in doc.Pages)
        {
            using var scanner = new TextScanner(doc.Context, page);
            while (scanner.Advance())
            {
                if (scanner.Glyph.MultiChar != null)
                {
                    sb.Append(scanner.Glyph.MultiChar);
                    totalChars += scanner.Glyph.MultiChar.Length;
                }
                else
                {
                    sb.Append(scanner.Glyph.Char);
                    totalChars++;
                }
            }
        }

        var extracted = sb.ToString();
        Assert.True(totalChars > 100);
        Assert.Contains("Table Of Content", extracted);
        Assert.Contains("Chapter 1", extracted);
        Assert.Contains("Paragraph 1.1", extracted);
    }

    [Fact]
    public void CommonUtil_LUT_And_SearchValues_Match_Expected_Classification()
    {
        byte[] whitespaces = { 0x00, 0x09, 0x0A, 0x0C, 0x0D, 0x20 };
        byte[] delimiters = { (byte)'(', (byte)')', (byte)'<', (byte)'>', (byte)'[', (byte)']', (byte)'{', (byte)'}', (byte)'/', (byte)'%' };
        byte[] numStarts = { (byte)'+', (byte)'-', (byte)'.', (byte)'0', (byte)'5', (byte)'9' };

        for (int b = 0; b <= 255; b++)
        {
            byte val = (byte)b;
            bool isWs = Array.IndexOf(whitespaces, val) >= 0;
            bool isDelim = Array.IndexOf(delimiters, val) >= 0;
            bool isNum = Array.IndexOf(numStarts, val) >= 0 || (val >= (byte)'0' && val <= (byte)'9');

            Assert.Equal(isWs, CommonUtil.IsWhiteSpace(val));
            Assert.Equal(isWs || isDelim, CommonUtil.IsDelimiterOrWhiteSpace(val));
            Assert.Equal(isWs || isDelim || isNum, CommonUtil.IsEndOfToken(val));
        }

        Assert.True(CommonUtil.IsNonBinary(0x09));

        var wsSample = Encoding.ASCII.GetBytes("   \t\r\n\0\f  stream");
        int p = 0;
        CommonUtil.SkipWhiteSpace(wsSample, ref p);
        Assert.Equal(10, p);
        Assert.Equal(10, CommonUtil.SkipWhiteSpaces(wsSample, 0));
        Assert.Equal(-1, CommonUtil.SkipWhiteSpaces(Encoding.ASCII.GetBytes("   \t"), 0));

        var tokSample = Encoding.ASCII.GetBytes("cm endobj/Next");
        int t1 = 0;
        CommonUtil.ScanTokenEnd(tokSample, ref t1);
        Assert.Equal(2, t1);
        int t2 = 3;
        CommonUtil.ScanTokenEnd(tokSample, ref t2);
        Assert.Equal(9, t2);

        var nameSample = Encoding.ASCII.GetBytes("/FlateDecode[1 2]");
        int nPos = 1;
        NameParser.SkipName(nameSample, ref nPos);
        Assert.Equal(12, nPos);
    }

    [Fact]
    public void WritingContext_Dense_MultiChunk_And_Sparse_HighObjNum_RoundTrips()
    {
        using var ms = new MemoryStream();
        var wc = new WritingContext(ms);
        wc.Initialize(1.7m);

        var rootDict = new PdfDictionary { [PdfName.TypeName] = PdfName.Catalog };
        var pagesDict = new PdfDictionary { [PdfName.TypeName] = PdfName.Pages };
        var pagesRef = PdfIndirectRef.Create(pagesDict);
        pagesRef.DeferWriting = true;
        var kids = new PdfArray();

        // Write > 300 objects (exceeds initial 256 dense buffer AND >64 xref chunk)
        for (int i = 0; i < 160; i++)
        {
            var pageDict = new PdfDictionary
            {
                [PdfName.TypeName] = PdfName.Page,
                [PdfName.Parent] = pagesRef
            };
            var extra = new PdfDictionary { ["Index"] = new PdfIntNumber(i) };
            pageDict["Custom"] = wc.WriteIndirectObject(PdfIndirectRef.Create(extra));
            kids.Add(wc.WriteIndirectObject(PdfIndirectRef.Create(pageDict)));
        }
        pagesDict[PdfName.Kids] = kids;
        pagesDict[PdfName.Count] = new PdfIntNumber(160);
        pagesRef.DeferWriting = false;
        rootDict[PdfName.Pages] = wc.WriteIndirectObject(pagesRef);

        var trailer = new PdfDictionary
        {
            [PdfName.Root] = wc.WriteIndirectObject(PdfIndirectRef.Create(rootDict))
        };

        wc.Complete(trailer);

        var pdfBytes = ms.ToArray();
        using var reopened = PdfDocument.Open(pdfBytes);
        Assert.Equal(160, reopened.Pages.Count);
        Assert.Equal(159, (int)reopened.Pages[159].NativeObject.Get<PdfDictionary>("Custom")!.Get<PdfNumber>("Index")!);
    }

    [Fact]
    public void WritingContext_Sparse_HighObjectNumber_RoundTrips()
    {
        using var ms = new MemoryStream();
        var wc = new WritingContext(ms, nextId: 1_048_580, docId: PdfDocument.GetNextId());
        wc.Initialize(1.7m);

        var pagesDict = new PdfDictionary
        {
            [PdfName.TypeName] = PdfName.Pages,
            [PdfName.Kids] = new PdfArray(),
            [PdfName.Count] = PdfCommonNumbers.Zero
        };
        var rootDict = new PdfDictionary
        {
            [PdfName.TypeName] = PdfName.Catalog,
            [PdfName.Pages] = wc.WriteIndirectObject(PdfIndirectRef.Create(pagesDict))
        };
        var trailer = new PdfDictionary
        {
            [PdfName.Root] = wc.WriteIndirectObject(PdfIndirectRef.Create(rootDict))
        };

        wc.Complete(trailer);

        var pdfBytes = ms.ToArray();
        using var reopened = PdfDocument.Open(pdfBytes);
        Assert.NotNull(reopened.Catalog);
        Assert.Empty(reopened.Pages);
    }
}
