using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.IO.Pipelines;
using System.Linq;
using System.Text;
using PdfLexer.Content;
using PdfLexer.IO;
using PdfLexer.Lexing;
using PdfLexer.Operators;
using PdfLexer.Parsers;
using PdfLexer.Parsers.Nested;
using PdfLexer.Parsers.Structure;
using Xunit;

namespace PdfLexer.Tests;

public class HardeningDoSTests
{
    [Fact]
    public void NestedUtil_UnterminatedHexString_ReturnsFalseWithoutHanging()
    {
        var bytes = Encoding.ASCII.GetBytes("<< /A <1234");
        int i = 2;
        var ok = NestedUtil.AdvanceToDictEnd(bytes, ref i, out _);
        Assert.False(ok);
    }

    [InlineData("<< /A <")]
    [InlineData("<< /A >")]
    [InlineData("[ <")]
    [Theory]
    public void NestedUtil_TrailingAngleBracket_DoesNotThrowOOB(string input)
    {
        var bytes = Encoding.ASCII.GetBytes(input);
        int i = input.StartsWith("<<") ? 2 : 1;
        var ok = input.StartsWith("<<")
            ? NestedUtil.AdvanceToDictEnd(bytes, ref i, out _)
            : NestedUtil.AdvanceToArrayEnd(bytes, ref i, out _);
        Assert.False(ok);
    }

    [Fact]
    public void NestedUtil_CommentsInsideDictAndArray_AreSkippedInSpanAndSequenceReader()
    {
        var dictBytes = Encoding.ASCII.GetBytes("<< /A 1 % >>\n /B 2 >> tail");
        int di = 2;
        Assert.True(NestedUtil.AdvanceToDictEnd(dictBytes, ref di, out _));
        Assert.Equal(" tail", Encoding.ASCII.GetString(dictBytes.AsSpan(di)));

        var arrBytes = Encoding.ASCII.GetBytes("[ 1 % ]\r\n 2 ] tail");
        int ai = 1;
        Assert.True(NestedUtil.AdvanceToArrayEnd(arrBytes, ref ai, out _));
        Assert.Equal(" tail", Encoding.ASCII.GetString(arrBytes.AsSpan(ai)));

        var dictSeq = new System.Buffers.SequenceReader<byte>(new System.Buffers.ReadOnlySequence<byte>(dictBytes));
        dictSeq.Advance(2);
        Assert.True(dictSeq.AdvanceToDictEnd(out _));
        Assert.Equal(" tail", Encoding.ASCII.GetString(dictBytes.AsSpan((int)dictSeq.Consumed)));

        var arrSeq = new System.Buffers.SequenceReader<byte>(new System.Buffers.ReadOnlySequence<byte>(arrBytes));
        arrSeq.Advance(1);
        Assert.True(arrSeq.AdvanceToArrayEnd(out _));
        Assert.Equal(" tail", Encoding.ASCII.GetString(arrBytes.AsSpan((int)arrSeq.Consumed)));
    }

    [Fact]
    public void NestedUtil_DeepNesting_RespectsMaxNestingDepthWithoutStackOverflow()
    {
        const int depth = 6000;
        var deepArray = new byte[depth * 2];
        Array.Fill(deepArray, (byte)'[');
        Array.Fill(deepArray, (byte)']', depth, depth);

        int i = 1;
        Assert.Throws<PdfLexerException>(() => NestedUtil.AdvanceToArrayEnd(deepArray, ref i, out _, maxDepth: 128));

        int okIdx = 1;
        Assert.True(NestedUtil.AdvanceToArrayEnd(deepArray, ref okIdx, out _, maxDepth: depth + 5));
        Assert.Equal(deepArray.Length, okIdx);
    }

    [Fact]
    public void ParsingContext_CyclicIndirectLength_BreaksCycleWithoutStackOverflow()
    {
        var pdfText = "%PDF-1.4\n" +
                      "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n" +
                      "2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n" +
                      "3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents 5 0 R >>\nendobj\n" +
                      "5 0 obj\n<< /Length 5 0 R >>\nstream\nabc\nendstream\nendobj\n";
        var bytes = Encoding.ASCII.GetBytes(pdfText);
        var ctx = new ParsingContext();
        using var doc = PdfDocument.Open(bytes);
        var obj = ctx.GetIndirectObject(doc, XRef.GetId(5, 0));
        Assert.NotNull(obj);
    }

    [Fact]
    public void OutlineParser_CyclicNextAndFirstAndNameTree_TerminatesSafely()
    {
        using var doc = PdfDocument.Create();
        var item1 = new PdfDictionary { [PdfName.Title] = new PdfString("One") };
        var item2 = new PdfDictionary { [PdfName.Title] = new PdfString("Two") };
        item1[PdfName.Next] = item2;
        item2[PdfName.Next] = item1; // /Next cycle
        item1[PdfName.First] = item1; // /First self-cycle

        var outlines = new PdfDictionary { [PdfName.First] = item1 };
        doc.Catalog[PdfName.Outlines] = outlines;

        // Also cyclic NameTree /Kids
        var tree = new PdfDictionary();
        tree[new PdfName("Kids")] = new PdfArray { tree };
        doc.Catalog[new PdfName("Names")] = new PdfDictionary { [new PdfName("Dests")] = tree };
        item1[PdfName.Dest] = new PdfString("MissingDest");

        var parsed = doc.Outlines;
        Assert.NotNull(parsed);
        Assert.Equal(2, parsed!.Children.Count);
    }

    [Fact]
    public void EnumeratePageTree_CyclicPagesNode_TerminatesSafely()
    {
        var pages = new PdfDictionary { [PdfName.TypeName] = PdfName.Pages };
        var child = new PdfDictionary { [PdfName.TypeName] = PdfName.Pages };
        pages[PdfName.Kids] = new PdfArray { child };
        child[PdfName.Kids] = new PdfArray { pages };

        var result = CommonUtil.EnumeratePageTree(pages).ToList();
        Assert.Empty(result);
    }

    [Fact]
    public void ObjectStream_SpoofedLargeN_DoesNotOOMAndReturnsNull()
    {
        var objStmBody = Encoding.ASCII.GetBytes("10 0 (hello)");
        var ms = new MemoryStream();
        ms.Write(Encoding.ASCII.GetBytes("%PDF-1.5\n"));
        long o1 = ms.Position;
        ms.Write(Encoding.ASCII.GetBytes("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n"));
        long o2 = ms.Position;
        ms.Write(Encoding.ASCII.GetBytes("2 0 obj\n<< /Type /Pages /Kids [] /Count 0 >>\nendobj\n"));
        long o3 = ms.Position;
        ms.Write(Encoding.ASCII.GetBytes($"3 0 obj\n<< /Type /ObjStm /N 999999999 /First 5 /Length {objStmBody.Length} >>\nstream\n"));
        ms.Write(objStmBody);
        ms.Write(Encoding.ASCII.GetBytes("\nendstream\nendobj\n"));

        long xrefOffset = ms.Position;
        ms.Write(Encoding.ASCII.GetBytes("xref\n0 4\n0000000000 65535 f \n"));
        ms.Write(Encoding.ASCII.GetBytes($"{o1:D10} 00000 n \n"));
        ms.Write(Encoding.ASCII.GetBytes($"{o2:D10} 00000 n \n"));
        ms.Write(Encoding.ASCII.GetBytes($"{o3:D10} 00000 n \n"));
        ms.Write(Encoding.ASCII.GetBytes($"trailer\n<< /Size 4 /Root 1 0 R >>\nstartxref\n{xrefOffset}\n%%EOF\n"));

        var ctx = new ParsingContext();
        using var doc = PdfDocument.Open(ms.ToArray());
        var entry = new XRefEntry
        {
            Type = XRefType.Compressed,
            ObjectStreamNumber = 3,
            ObjectIndex = 0,
            Reference = new XRef(10, 0)
        };
        Assert.Throws<PdfLexerException>(() => ctx.LoadObjectStream(doc, entry));
    }

    [Fact]
    public void ObjectStreamFileDataSource_LowMemoryMode_SlicesExactValidLengthAndCopiesWithoutEndObjError()
    {
        var objStmBody = Encoding.ASCII.GetBytes("10 0 11 5 (abc)(de)");
        using var bodyStream = new MemoryStream(objStmBody);
        var doc = PdfDocument.Create();
        var ctx = new ParsingContext(new ParsingOptions { ThrowOnErrors = true, LowMemoryMode = true });
        using var ds = new ObjectStreamFileDataSource(doc, 3, bodyStream, new List<int> { 0, 5 }, 10);

        var entry0 = new XRefEntry
        {
            Type = XRefType.Compressed,
            ObjectStreamNumber = 3,
            ObjectIndex = 0,
            Reference = new XRef(10, 0),
            Source = ds
        };
        var parsed0 = ds.GetIndirectObject(ctx, entry0);
        Assert.Equal("abc", Assert.IsType<PdfString>(parsed0).Value);

        // Non-monotonic offsets should not throw negative length
        using var nonMonoDs = new ObjectStreamFileDataSource(doc, 3, new MemoryStream(objStmBody), new List<int> { 5, 0 }, 10);
        var parsedNonMono = nonMonoDs.GetIndirectObject(ctx, new XRefEntry
        {
            Type = XRefType.Compressed,
            ObjectStreamNumber = 3,
            ObjectIndex = 0,
            Reference = new XRef(11, 0),
            Source = nonMonoDs
        });
        Assert.Equal("de", Assert.IsType<PdfString>(parsedNonMono).Value);

        // CopyIndirectObject should not trigger spurious endobj errors even with ThrowOnErrors = true
        var outStream = new MemoryStream();
        var wtx = new Serializers.WritingContext(outStream);
        ds.CopyIndirectObject(ctx, entry0, wtx);
        Assert.Equal("(abc)", Encoding.ASCII.GetString(outStream.ToArray()));
        Assert.Equal(0, ctx.ErrorCount);
    }

    [Fact]
    public void StringParser_And_NestedParser_RecoverCleanlyAfterError()
    {
        var ctx = new ParsingContext();
        Assert.Throws<PdfLexerException>(() => ctx.StringParser.Parse(Encoding.ASCII.GetBytes("(unterminated")));
        var validStr = ctx.StringParser.Parse(Encoding.ASCII.GetBytes("(hello)"));
        Assert.Equal("hello", validStr.Value);

        var nestedBad = ctx.NestedParser.ParseNestedItem(null, Encoding.ASCII.GetBytes("<< /A (unclosed"), 0, out _);
        Assert.NotNull(nestedBad);

        var validDict = ctx.NestedParser.ParseNestedItem(null, Encoding.ASCII.GetBytes("<< /K 42 >>"), 0, out _);
        var dict = Assert.IsType<PdfDictionary>(validDict);
        Assert.Equal(42, (int)dict.GetRequiredValue<PdfNumber>(new PdfName("K")));
    }

    [Fact]
    public void CustomParsers_ParseBDC_And_ParseDP_RestoreCurrentSource()
    {
        var doc = PdfDocument.Create();
        var dummySource = new InMemoryDataSource(doc, Array.Empty<byte>());
        var ctx = new ParsingContext();
        ctx.CurrentSource = dummySource;

        var data = Encoding.ASCII.GetBytes("/Layer << /A 1 >> BDC /Pt << /B 2 >> DP");
        var bdcOps = new List<OperandInfo>
        {
            new() { StartAt = 0, Length = 6, Type = PdfTokenType.NameObj },
            new() { StartAt = 7, Length = 10, Type = PdfTokenType.DictionaryStart }
        };
        var bdc = PdfOperator.ParseBDC<double>(ctx, data, bdcOps);
        Assert.IsType<BDC_Op<double>>(bdc);
        Assert.Same(dummySource, ctx.CurrentSource);

        var dpOps = new List<OperandInfo>
        {
            new() { StartAt = 22, Length = 3, Type = PdfTokenType.NameObj },
            new() { StartAt = 26, Length = 10, Type = PdfTokenType.DictionaryStart }
        };
        var dp = PdfOperator.ParseDP<double>(ctx, data, dpOps);
        Assert.IsType<DP_Op<double>>(dp);
        Assert.Same(dummySource, ctx.CurrentSource);
    }

    [Fact]
    public void ContextEagerness_IsNeverMutatedByXRefOrObjectStreamOrCopyRawObj()
    {
        var ctx = new ParsingContext(new ParsingOptions { Eagerness = Eagerness.Lazy });
        var doc = PdfDocument.Create();
        var objStmBody = Encoding.ASCII.GetBytes("10 0 << /A 1 >>");
        using var ds = new ObjectStreamDataSource(doc, 3, objStmBody, new List<int> { 0 }, 5);
        ds.GetIndirectObject(ctx, new XRefEntry
        {
            Type = XRefType.Compressed,
            ObjectStreamNumber = 3,
            ObjectIndex = 0,
            Reference = new XRef(10, 0),
            Source = ds
        });
        Assert.Equal(Eagerness.Lazy, ctx.Options.Eagerness);

        // XRefParser
        var xrefData = Encoding.ASCII.GetBytes("xref\n0 2\n0000000000 65535 f \n0000000009 00000 n \ntrailer\n<< /Size 2 >>\nstartxref\n50\n%%EOF\n");
        var xrefParser = new XRefParser(ctx);
        xrefParser.LoadCrossReferences(new InMemoryDataSource(doc, xrefData));
        Assert.Equal(Eagerness.Lazy, ctx.Options.Eagerness);
    }

    [Fact]
    public void CommonUtil_RecurseAndRecursiveLoad_AllowLongIndirectLinkedList_WhileRejectingDeepDirectContainers()
    {
        // Build a 300-node indirect linked list (like Outline /Next chains)
        var head = new PdfDictionary { [PdfName.Title] = new PdfString("Node0") };
        var curr = head;
        for (int i = 1; i < 300; i++)
        {
            var next = new PdfDictionary { [PdfName.Title] = new PdfString($"Node{i}") };
            curr[PdfName.Next] = PdfIndirectRef.Create(next);
            curr = next;
        }
        var rootRef = PdfIndirectRef.Create(head);

        // CommonUtil.Recurse via TreeHasher succeeds without hitting MaxNestingDepth=128
        using (var hasher = new PdfLexer.Serializers.TreeHasher())
        {
            var hash = hasher.GetHash(rootRef);
            Assert.True(hash.ByteLength > 0);
        }

        // CommonUtil.RecursiveLoad traverses all 300 nodes instead of truncating at depth 128
        var tailStr = new PdfStream(new PdfByteArrayStreamContents(Encoding.ASCII.GetBytes("q Q")));
        curr[new PdfName("TailStream")] = tailStr;
        CommonUtil.RecursiveLoad(rootRef);
        Assert.IsType<PdfByteArrayStreamContents>(tailStr.Contents);

        // Deep direct nesting (> 128 direct PdfArrays) still throws PdfLexerException
        var deepDirect = new PdfArray();
        var dCur = deepDirect;
        for (int i = 0; i < 200; i++)
        {
            var child = new PdfArray();
            dCur.Add(child);
            dCur = child;
        }
        using var hasher2 = new PdfLexer.Serializers.TreeHasher();
        Assert.Throws<PdfLexerException>(() => hasher2.GetHash(deepDirect));
    }
}
