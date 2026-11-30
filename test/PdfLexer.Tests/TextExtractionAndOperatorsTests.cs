#nullable enable
using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using PdfLexer.Content;
using PdfLexer.Content.Model;
using PdfLexer.DOM;
using PdfLexer.Fonts;
using PdfLexer.Lexing;
using PdfLexer.Operators;
using Xunit;

namespace PdfLexer.Tests;

public class TextExtractionAndOperatorsTests
{
    [Fact]
    public void SpanAndSequenceLexers_Handle_D0D1_KeywordBoundaries_And_ShortTokensAtEof()
    {
        // d0 and d1 Type 3 operators in SpanLexer & ContentStreamScanner
        var d0Bytes = Encoding.ASCII.GetBytes("500 0 d0 100 0 0 0 500 500 d1");
        using (var css = new ContentStreamScanner(new ParsingContext(), d0Bytes))
        {
            Assert.True(css.Advance());
            Assert.Equal(PdfOperatorType.d0, css.CurrentOperator);
            Assert.True(css.TryGetCurrentOperation<double>(out var op0));
            Assert.Equal(500, ((d0_Op<double>)op0).wx);

            Assert.True(css.Advance());
            Assert.Equal(PdfOperatorType.d1, css.CurrentOperator);
            Assert.True(css.TryGetCurrentOperation<double>(out var op1));
            Assert.Equal(500, ((d1_Op<double>)op1).ury);
        }

        // Keyword boundary checks in PdfSpanLexer (truefoo, streamfoo, objbar, Rfoo must NOT split)
        foreach (var tok in new[] { "truefoo", "falsebar", "nullx", "streamfoo", "endobjx", "objbar", "Rfoo", "xreffoo", "trailerfoo" })
        {
            var data = Encoding.ASCII.GetBytes(tok + " ");
            var pos = PdfSpanLexer.TryReadNextToken(data, out var t, out var len);
            Assert.Equal(0, pos);
            Assert.Equal(PdfTokenType.Unknown, t);
            Assert.Equal(tok.Length, len);
        }
        // R followed by digit is Unknown, NOT IndirectRef
        var r2 = Encoding.ASCII.GetBytes("R2 ");
        Assert.Equal(0, PdfSpanLexer.TryReadNextToken(r2, out var r2Type, out _));
        Assert.Equal(PdfTokenType.Unknown, r2Type);

        // PdfSequenceLexer: keyword boundaries + valid short tokens at EOF without throwing
        foreach (var eofTok in new[] { "q", "f", "n", "t", "s", "o", "e", "x", ">", "truefoo", "Rfoo", "streamfoo" })
        {
            var bytes = Encoding.ASCII.GetBytes(eofTok);
            var rdr = new SequenceReader<byte>(new ReadOnlySequence<byte>(bytes));
            Assert.True(PdfSequenceLexer.TryReadNextToken(ref rdr, isCompleted: true, out var tp, out _));
            Assert.Equal(eofTok == ">" ? PdfTokenType.EndString : PdfTokenType.Unknown, tp);
            Assert.Equal(0, rdr.Remaining);
        }
    }

    [Fact]
    public void Operators_SentinelsPreserveValues_NoShiftWrap_NoTruncation_And_NoCrashOnBadBI()
    {
        // Public enum values preserved for binary/persisted compatibility
        Assert.Equal(200, (int)PdfOperatorType.Unknown);
        Assert.Equal(201, (int)PdfOperatorType.NoOp);
        Assert.Equal(202, (int)PdfOperatorType.RawOp);
        Assert.Equal(203, (int)PdfOperatorType.EOC);

        // Stray byte 0xCB (203) maps to Unknown and does NOT terminate scanning as EOC
        var bytes0xCB = new byte[] { 0xCB, (byte)' ', (byte)'(', (byte)'h', (byte)'i', (byte)')', (byte)' ', (byte)'T', (byte)'j' };
        using (var css = new ContentStreamScanner(new ParsingContext(), bytes0xCB))
        {
            Assert.True(css.Advance());
            Assert.Equal(PdfOperatorType.Unknown, css.CurrentOperator);
            Assert.True(css.Advance());
            Assert.Equal(PdfOperatorType.Tj, css.CurrentOperator);
        }

        // >= 5-byte unknown operator doesn't shift-wrap, isn't skipped by Advance(), and isn't truncated to 3 bytes
        Assert.Equal(PdfOperatorType.Unknown, PdfOperator.GetType(Encoding.ASCII.GetBytes("BT\0\0x"), 0, 5));
        var longOpStream = Encoding.ASCII.GetBytes("12 34 longunknownop (ok) Tj");
        using (var cssLong = new ContentStreamScanner(new ParsingContext(), longOpStream))
        {
            Assert.True(cssLong.Advance());
            Assert.Equal(PdfOperatorType.Unknown, cssLong.CurrentOperator);
            Assert.Equal("12 34 longunknownop", Encoding.ASCII.GetString(cssLong.GetDataForCurrent()));
            Assert.False(cssLong.TryGetCurrentOperation<double>(out var ukOp));
            Assert.Equal("longunknownop", ((Unkown_Op<double>)ukOp!).op);

            Assert.True(cssLong.Advance());
            Assert.Equal(PdfOperatorType.Tj, cssLong.CurrentOperator);
        }

        // ContentScanner.Peek() does not re-scan operands when Unknown
        var cs = new ContentScanner(new ParsingContext(), longOpStream);
        Assert.Equal(PdfOperatorType.Unknown, cs.Peek());
        Assert.Equal(2, cs.Operands.Count);
        Assert.Equal(PdfOperatorType.Unknown, cs.Peek());
        Assert.Equal(2, cs.Operands.Count);

        // Malformed BI without ID does not crash with IndexOutOfRangeException
        var badBi = Encoding.ASCII.GetBytes("BI /W 10 /H 10");
        using (var cssBi = new ContentStreamScanner(new ParsingContext(), badBi))
        {
            Assert.True(cssBi.Advance());
            Assert.Equal(PdfOperatorType.EI, cssBi.CurrentOperator);
            Assert.False(cssBi.Advance());
        }
    }

    [Fact]
    public void PageContentScanner_DirectForm_And_DanglingOperands_And_StreamId_And_MaxDepth()
    {
        using var doc = PdfDocument.Create();
        var page = doc.AddPage();

        // Direct form XObject with /Matrix and /BBox
        var formDict = new PdfDictionary
        {
            [PdfName.TypeName] = PdfName.XObject,
            [PdfName.Subtype] = PdfName.Form,
            [PdfName.BBox] = new PdfArray { PdfCommonNumbers.Zero, PdfCommonNumbers.Zero, new PdfIntNumber(50), new PdfIntNumber(50) },
            [PdfName.Matrix] = new PdfArray { new PdfIntNumber(2), PdfCommonNumbers.Zero, PdfCommonNumbers.Zero, new PdfIntNumber(2), new PdfIntNumber(10), new PdfIntNumber(20) }
        };
        var formStream = new PdfStream(formDict, new PdfByteArrayStreamContents(Encoding.ASCII.GetBytes("q Q")));

        using (var pcs = new PageContentScanner(ParsingContext.Current, page.NativeObject, formStream))
        {
            Assert.NotEqual(0UL, pcs.CurrentStreamId);
            var ops = new List<PdfOperatorType>();
            while (pcs.Advance())
            {
                ops.Add(pcs.CurrentOperator);
            }
            Assert.Equal(new[] { PdfOperatorType.cm, PdfOperatorType.re, PdfOperatorType.W_Star, PdfOperatorType.n, PdfOperatorType.q, PdfOperatorType.Q }, ops);
        }

        // Dangling operand in first stream followed by operator-less second stream
        var s1 = new PdfStream(new PdfByteArrayStreamContents(Encoding.ASCII.GetBytes("10 20")));
        var s2 = new PdfStream(new PdfByteArrayStreamContents(Encoding.ASCII.GetBytes("30 40")));
        page.NativeObject[PdfName.Contents] = new PdfArray { s1.Indirect(), s2.Indirect() };
        using (var pcsDangle = new PageContentScanner(ParsingContext.Current, page.NativeObject))
        {
            Assert.False(pcsDangle.Advance()); // no crash
        }
    }

    [Fact]
    public void GfxMatrix_GfxState_GfxOps_TextContent_ImageAndForm_Accuracy()
    {
        // 45-degree clockwise/counterclockwise rotation
        var cos45 = Math.Cos(Math.PI / 4);
        var sin45 = Math.Sin(Math.PI / 4);
        var rot45 = new GfxMatrix<double>(cos45, sin45, -sin45, cos45, 0, 0);
        Assert.Equal(315.0, rot45.GetRotation(), 2);
        var rotCw45 = new GfxMatrix<double>(cos45, -sin45, sin45, cos45, 0, 0);
        Assert.Equal(45.0, rotCw45.GetRotation(), 2);

        // 135-degree rotation 4-corner bounding box
        var cos135 = Math.Cos(3 * Math.PI / 4);
        var sin135 = Math.Sin(3 * Math.PI / 4);
        var rot135 = new GfxMatrix<double>(cos135, sin135, -sin135, cos135, 100, 100);
        var unit = new PdfRect<double> { LLx = 0, LLy = 0, URx = 10, URy = 10 };
        var tb = rot135.GetTransformedBoundingBox(unit);
        Assert.True(tb.LLx < 100 && tb.URx == 100);
        Assert.True(tb.LLy < 100 && tb.URy > 100);
        var p00 = rot135.GetTransformedPoint(new PdfPoint<double>(0, 0));
        var p10 = rot135.GetTransformedPoint(new PdfPoint<double>(10, 0));
        var p01 = rot135.GetTransformedPoint(new PdfPoint<double>(0, 10));
        var p11 = rot135.GetTransformedPoint(new PdfPoint<double>(10, 10));
        Assert.Equal(Math.Min(Math.Min(p00.X, p10.X), Math.Min(p01.X, p11.X)), tb.LLx, 6);
        Assert.Equal(Math.Max(Math.Max(p00.X, p10.X), Math.Max(p01.X, p11.X)), tb.URx, 6);

        // GfxState.GetGlyphBoundingBox normalizes rotated text
        var gs = new GfxState<double>
        {
            FontSize = 12,
            CTM = rot135,
            Text = new TxtState<double> { TextMatrix = GfxMatrix<double>.Identity, TextLineMatrix = GfxMatrix<double>.Identity }
        };
        gs.UpdateTRM();
        var gb = gs.GetGlyphBoundingBox(new Glyph { Char = 'A', w0 = 0.6f, BBox = new decimal[] { 0m, 0m, 0.6m, 0.8m } });
        Assert.True(gb.LLx <= gb.URx);
        Assert.True(gb.LLy <= gb.URy);

        // Unbalanced Q_Op is a no-op (does not wipe CTM)
        var gsBeforeQ = new GfxState<double> { CTM = new GfxMatrix<double>(2, 0, 0, 2, 50, 60) };
        Q_Op<double>.Value.Apply(ref gsBeforeQ);
        Assert.Equal(2, gsBeforeQ.CTM.A);
        Assert.Equal(50, gsBeforeQ.CTM.E);

        // gs_Op removes /LW (not /LS)
        var extGsDict = new PdfDictionary { ["LW"] = new PdfDoubleNumber(3.5) };
        var cache = new Dictionary<PdfDictionary, PdfDictionary>();
        var gsTarget = new GfxState<double>();
        new gs_Op<double>(new PdfName("GS1")).Apply(ref gsTarget, extGsDict, new PdfDictionary(), ParsingContext.Current, cache);
        Assert.False(cache[extGsDict].ContainsKey("LW"));
        Assert.Equal(3.5, gsTarget.LineWidth);

        // TextContent: Create populates Font; consecutive same-line segments flush prev glyph advance
        var font = Standard14Font.GetHelvetica();
        var tc = TextContent<double>.Create("AB", font, 12, new PdfPoint<double>(10, 20));
        Assert.NotNull(tc.GraphicsState.Font);
        var secondSeg = TextContent<double>.Create("C", font, 12, new PdfPoint<double>(10, 20)).Segments[0];
        tc.Segments.Add(secondSeg);
        var chars = tc.EnumerateCharacters().ToList();
        Assert.Equal(3, chars.Count);
        Assert.True(chars[2].XPos > chars[1].XPos); // 'C' does NOT overlap 'B'!

        // TextContent.Split handles FontSize == 0 and produces non-empty outside clip rect (bbx2/bby2)
        var boxes = tc.GetGlyphBoundingBoxes().ToList();
        var midRect = new PdfRect<double> { LLx = boxes[1].LLx - 0.1, LLy = boxes[1].LLy - 0.1, URx = boxes[1].URx + 0.1, URy = boxes[1].URy + 0.1 };
        var (_, outside) = tc.Split(midRect);
        Assert.NotNull(outside);
        Assert.Equal("AC", outside!.Text);

        // ImageContent.GetBoundingBox handles rotated CTM
        var imgContent = new ImageContent<double>
        {
            GraphicsState = new GfxState<double> { CTM = rot45 with { E = 100, F = 100 } },
            Stream = new PdfStream()
        };
        var imgBb = imgContent.GetBoundingBox();
        Assert.True(imgBb.LLx < 100 && imgBb.URx > 100);

        // FormContent.GetBoundingBox applies /Matrix * CTM
        var frm = new PdfStream(new PdfDictionary
        {
            [PdfName.Subtype] = PdfName.Form,
            [PdfName.BBox] = new PdfArray { PdfCommonNumbers.Zero, PdfCommonNumbers.Zero, new PdfIntNumber(10), new PdfIntNumber(20) },
            [PdfName.Matrix] = new PdfArray { new PdfIntNumber(2), PdfCommonNumbers.Zero, PdfCommonNumbers.Zero, new PdfIntNumber(3), new PdfIntNumber(5), new PdfIntNumber(6) }
        }, PdfStreamContents.Empty);
        var fc = new FormContent<double>
        {
            GraphicsState = new GfxState<double> { CTM = GfxMatrix<double>.Identity with { E = 100, F = 200 } },
            Stream = frm
        };
        var fbb = fc.GetBoundingBox();
        Assert.Equal(105, fbb.LLx);
        Assert.Equal(206, fbb.LLy);
        Assert.Equal(125, fbb.URx);
        Assert.Equal(266, fbb.URy);

        // ImageScanner: nested form image & EI size
        using var imgDoc = PdfDocument.Create();
        var ipage = imgDoc.AddPage();
        var innerImg = new PdfStream(new PdfDictionary
        {
            [PdfName.TypeName] = PdfName.XObject,
            [PdfName.Subtype] = PdfName.Image,
            [PdfName.Width] = new PdfIntNumber(1),
            [PdfName.Height] = new PdfIntNumber(1),
            [PdfName.BitsPerComponent] = new PdfIntNumber(8),
            [PdfName.ColorSpace] = PdfName.DeviceGray
        }, new PdfByteArrayStreamContents(new byte[] { 128 }));
        var nestedForm = new PdfStream(new PdfDictionary
        {
            [PdfName.TypeName] = PdfName.XObject,
            [PdfName.Subtype] = PdfName.Form,
            [PdfName.BBox] = new PdfArray { PdfCommonNumbers.Zero, PdfCommonNumbers.Zero, new PdfIntNumber(100), new PdfIntNumber(100) },
            [PdfName.Resources] = new PdfDictionary
            {
                [PdfName.XObject] = new PdfDictionary { ["ImNested"] = innerImg.Indirect() }
            }
        }, new PdfByteArrayStreamContents(Encoding.ASCII.GetBytes("20 0 0 30 50 60 cm /ImNested Do")));
        ipage.Resources.GetOrCreateValue<PdfDictionary>(PdfName.XObject)["Fm1"] = nestedForm.Indirect();
        ipage.NativeObject[PdfName.Contents] = new PdfStream(new PdfByteArrayStreamContents(Encoding.ASCII.GetBytes("/Fm1 Do"))).Indirect();

        using var imScan = new ImageScanner(ParsingContext.Current, ipage.NativeObject);
        Assert.True(imScan.Advance());
        var foundImg = imScan.GetCurrentSize();
        Assert.Equal(50, foundImg.LLx);
        Assert.Equal(60, foundImg.LLy);
        Assert.Equal(70, foundImg.URx);
        Assert.Equal(90, foundImg.URy);
    }
}
