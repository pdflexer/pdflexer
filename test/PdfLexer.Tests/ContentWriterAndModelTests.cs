#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using PdfLexer.Content;
using PdfLexer.Content.Model;
using PdfLexer.DOM;
using PdfLexer.Fonts;
using PdfLexer.Operators;
using PdfLexer.Serializers;
using PdfLexer.Writing;
using Xunit;

namespace PdfLexer.Tests;

public class ContentWriterAndModelTests
{
    private sealed class StubWordSpaceFont : IWritableFont
    {
        private static readonly IWritableFont Inner = Standard14Font.GetHelvetica();
        public PdfDictionary GetPdfFont() => Inner.GetPdfFont();
        public double LineHeight => 1.2;
        public bool SpaceIsWordSpace() => false;

        public IEnumerable<GlyphOrShift> GetGlyphs(string text) => Inner.GetGlyphs(text);

        public IEnumerable<SizedChar> ConvertFromUnicode(string text, int start, int length, byte[] buffer)
        {
            for (var i = 0; i < length; i++)
            {
                var ch = text[start + i];
                buffer[0] = (byte)ch;
                yield return new SizedChar
                {
                    ByteCount = 1,
                    Width = ch == ' ' ? 0.278 : 0.5,
                    PrevKern = 0,
                    AddWordSpace = ch == ' '
                };
            }
        }
    }

    private static byte[] SerializeOpNumberDouble(double value)
    {
        using var ms = new MemoryStream();
        PdfOperator.Writedouble(value, ms);
        return ms.ToArray();
    }

    [Fact]
    public void NumberFormatting_Handles_SmallFixedPoint_NegZero_NonFinite_And_Extremes()
    {
        Assert.Equal("0.00001", Encoding.ASCII.GetString(SerializeOpNumberDouble(1e-5)).TrimEnd());
        Assert.Equal("0.00000000015", Encoding.ASCII.GetString(SerializeOpNumberDouble(1.5e-10)).TrimEnd());
        Assert.Equal("0", Encoding.ASCII.GetString(SerializeOpNumberDouble(-0.0)).TrimEnd());
        Assert.Equal("0", Encoding.ASCII.GetString(SerializeOpNumberDouble(double.NaN)).TrimEnd());
        Assert.Equal("0", Encoding.ASCII.GetString(SerializeOpNumberDouble(double.PositiveInfinity)).TrimEnd());
        Assert.Equal("0", Encoding.ASCII.GetString(SerializeOpNumberDouble(double.NegativeInfinity)).TrimEnd());

        var largeStr = Encoding.ASCII.GetString(SerializeOpNumberDouble(1e30)).TrimEnd();
        Assert.DoesNotContain("E", largeStr, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith("1000000000000000", largeStr);
        Assert.Equal(1e30, double.Parse(largeStr, System.Globalization.CultureInfo.InvariantCulture));

        // float overload
        using (var ms = new MemoryStream())
        {
            PdfOperator.Writefloat(float.NaN, ms);
            ms.WriteByte((byte)' ');
            PdfOperator.Writefloat(-0.0f, ms);
            ms.WriteByte((byte)' ');
            PdfOperator.Writefloat(1e-5f, ms);
            var text = Encoding.ASCII.GetString(ms.ToArray());
            Assert.Equal("0 0 0.00001", text);
        }

        // NumberSerializer
        using (var ms = new MemoryStream())
        {
            var ns = new NumberSerializer();
            ns.WriteToStream(new PdfDoubleNumber(double.PositiveInfinity), ms);
            ms.WriteByte((byte)' ');
            ns.WriteToStream(new PdfDoubleNumber(1e-5), ms);
            var text = Encoding.ASCII.GetString(ms.ToArray());
            Assert.Equal("0 0.00001", text);
        }
    }

    [Fact]
    public void ContentWriter_TracksGfxState_AnchorsTransforms_And_HandlesWordSpacingAndZeroFont()
    {
        var res = new PdfDictionary();
        var writer = new ContentWriter<double>(res);

        // LineJoin / LineWidth / LineCap & Colors update GfxState
        writer.LineWidth(3.5)
              .LineCap(CapStyle.ROUND)
              .LineJoin(JoinStyle.BEVEL)
              .SetStrokingRGB(0.2, 0.4, 0.6)
              .SetFillRGB(0.1, 0.3, 0.5)
              .SetStrokingCMYK(0.1, 0.2, 0.3, 0.4)
              .SetFillCMYK(0.2, 0.3, 0.4, 0.5)
              .SetStrokingGray(0.25)
              .SetFillGray(0.75);

        Assert.Equal(3.5, writer.GfxState.LineWidth);
        Assert.Equal((int)CapStyle.ROUND, writer.GfxState.LineCap);
        Assert.Equal((int)JoinStyle.BEVEL, writer.GfxState.LineJoin);
        Assert.NotNull(writer.GfxState.ColorStroking);
        Assert.NotNull(writer.GfxState.Color);

        // ScaleAt anchor invariance: (100, 200) maps to (100, 200) under CTM
        var wScale = new ContentWriter<double>(new PdfDictionary());
        wScale.ScaleAt(2.0, 3.0, 100.0, 200.0);
        var sp1 = wScale.GfxState.CTM.GetTransformedPoint(new PdfPoint<double>(100.0, 200.0));
        Assert.Equal(100.0, sp1.X, 6);
        Assert.Equal(200.0, sp1.Y, 6);
        var sp2 = wScale.GfxState.CTM.GetTransformedPoint(new PdfPoint<double>(110.0, 210.0));
        Assert.Equal(120.0, sp2.X, 6);
        Assert.Equal(230.0, sp2.Y, 6);

        // RotateAt anchor invariance: (50, 50) maps to (50, 50), and (60, 50) maps to (50, 60) at +90 deg
        var wRot = new ContentWriter<double>(new PdfDictionary());
        wRot.RotateAt(90.0, 50.0, 50.0);
        var rp1 = wRot.GfxState.CTM.GetTransformedPoint(new PdfPoint<double>(50.0, 50.0));
        Assert.Equal(50.0, rp1.X, 6);
        Assert.Equal(50.0, rp1.Y, 6);
        var rp2 = wRot.GfxState.CTM.GetTransformedPoint(new PdfPoint<double>(60.0, 50.0));
        Assert.Equal(50.0, rp2.X, 6);
        Assert.Equal(60.0, rp2.Y, 6);

        // Empty text & FontSize == 0 do not crash
        var wZero = new ContentWriter<double>(new PdfDictionary());
        wZero.Font(Standard14Font.GetHelvetica(), 0.0).Text("").Text("A").EndText();
        var zeroStream = Encoding.ASCII.GetString(wZero.Complete().GetDecodedData());
        Assert.Contains("(A)", zeroStream);

        // WordSpacing negative shift in TJ: -1000 * ws / fs = -1000 * 5 / 10 = -500
        var wWs = new ContentWriter<double>(new PdfDictionary());
        wWs.Font(new StubWordSpaceFont(), 10.0);
        wWs.Op(new Tw_Op<double>(5.0));
        wWs.Text("A B").EndText();
        var wsText = Encoding.ASCII.GetString(wWs.Complete().GetDecodedData());
        Assert.Contains("-500", wsText);
    }

    [Fact]
    public void ContentWriterModel_Handles_UncoloredPattern_SMask_MCProps_TextClip7_And_OCGDedup()
    {
        // Uncolored tiling pattern: PatternType 1, PaintType 2 preserves color components before pattern name
        var patDict = new PdfDictionary
        {
            [new PdfName("PatternType")] = new PdfIntNumber(1),
            [new PdfName("PaintType")] = new PdfIntNumber(2),
            [new PdfName("TilingType")] = new PdfIntNumber(1),
            [PdfName.BBox] = new PdfArray { new PdfIntNumber(0), new PdfIntNumber(0), new PdfIntNumber(10), new PdfIntNumber(10) },
            [new PdfName("XStep")] = new PdfIntNumber(10),
            [new PdfName("YStep")] = new PdfIntNumber(10),
        };
        var patStream1 = new PdfStream(patDict, new PdfByteArrayStreamContents(Encoding.ASCII.GetBytes("0 0 10 10 re f")));
        var patDict2 = patDict.CloneShallow();
        var patStream2 = new PdfStream(patDict2, new PdfByteArrayStreamContents(Encoding.ASCII.GetBytes("0 0 5 5 re f")));

        var scn1 = new scn_Op<double>(new List<double> { 0.25, 0.5, 0.75 }, new PdfName("P1")) { Pattern = patStream1 };
        var scn2 = new scn_Op<double>(new List<double> { 0.9, 0.1, 0.1 }, new PdfName("P1")) { Pattern = patStream1 };
        var scn3 = new scn_Op<double>(new List<double> { 0.9, 0.1, 0.1 }, new PdfName("P2")) { Pattern = patStream2 };

        var gs1 = new GfxState<double>
        {
            ColorSpace = new PdfArray { PdfName.Pattern, PdfName.DeviceRGB },
            Color = scn1,
        };
        var gs2 = gs1 with { Color = scn2 };
        var gs3 = gs1 with { Color = scn3 };

        var subPath = new SubPath<double>
        {
            XPos = 0,
            YPos = 0,
            Operations = new List<IPathCreatingOp<double>> { new l_Op<double>(10, 10) }
        };

        var p1 = new PathSequence<double>
        {
            GraphicsState = gs1,
            Paths = new List<SubPath<double>> { subPath },
            Closing = f_Op<double>.Value
        };
        var p2 = new PathSequence<double>
        {
            GraphicsState = gs2,
            Paths = new List<SubPath<double>> { subPath },
            Closing = f_Op<double>.Value
        };
        var p3 = new PathSequence<double>
        {
            GraphicsState = gs3,
            Paths = new List<SubPath<double>> { subPath },
            Closing = f_Op<double>.Value
        };

        // Pre-seed Properties with PL0 so collision check in MarkedContent picks a fresh key
        var existingRes = new PdfDictionary
        {
            [new PdfName("Properties")] = new PdfDictionary
            {
                [new PdfName("PL0")] = new PdfDictionary { [new PdfName("Existing")] = PdfBoolean.True }
            }
        };

        var extDict = new ExtGraphicsDict<double>
        {
            CTM = GfxMatrix<double>.Identity,
            Dict = new PdfDictionary { [PdfName.SMask] = new PdfDictionary { [PdfName.S] = PdfName.Alpha } }
        };
        var pSMask = new PathSequence<double>
        {
            GraphicsState = new GfxState<double>
            {
                CTM = new GfxMatrix<double>(0, 0, 0, 0, 0, 0), // singular CTM should not crash SMask reset
                ExtDict = extDict,
            },
            Paths = new List<SubPath<double>> { subPath },
            Closing = S_Op<double>.Value
        };

        var prop1 = new PdfDictionary { [new PdfName("K")] = new PdfIntNumber(1) };
        var prop2 = new PdfDictionary { [new PdfName("K")] = new PdfIntNumber(2) };
        var mc1 = new MarkedContentGroup<double>(new MarkedContent(new PdfName("Span")) { PropList = prop1 })
        {
            GraphicsState = new GfxState<double>()
        };
        mc1.Children.AddRange(new IContentNode<double>[] { p1, p2, p3, pSMask });

        var mc2 = new MarkedContentGroup<double>(new MarkedContent(new PdfName("Span")) { PropList = prop2 })
        {
            GraphicsState = new GfxState<double>()
        };
        mc2.Children.Add(p3);

        var cw = new ContentWriter<double>(existingRes);
        cw.AddContent(new List<IContentNode<double>> { mc1, mc2 });

        var written = Encoding.ASCII.GetString(cw.Complete().GetDecodedData());
        // Uncolored tiling pattern components emitted for both scn1 and scn2 despite sharing pattern/name
        Assert.Contains("0.25 0.5 0.75", written);
        Assert.Contains("0.9 0.1 0.1", written);
        // Distinct pattern instances both allocated in pattern resources
        var patRes = existingRes.Get<PdfDictionary>(PdfName.Pattern)!;
        Assert.Equal(2, patRes.Count);

        // Properties key collision avoided (existing PL0 preserved, new keys allocated)
        var props = existingRes.Get<PdfDictionary>(new PdfName("Properties"))!;
        Assert.True(props.Get<PdfDictionary>(new PdfName("PL0"))!.ContainsKey(new PdfName("Existing")));
        Assert.True(props.Count >= 3);

        // 7 Tr emitted inside BT .. ET block when writing parsed text clipping path
        var clipPage = new PdfDictionary
        {
            [PdfName.Resources] = new PdfDictionary
            {
                [PdfName.Font] = new PdfDictionary { [new PdfName("F1")] = Standard14Font.GetHelvetica().GetPdfFont() }
            },
            [PdfName.Contents] = new PdfStream(new PdfDictionary(), new PdfByteArrayStreamContents(
                Encoding.ASCII.GetBytes("BT /F1 12 Tf 7 Tr (Clip) Tj ET 0 0 10 10 re S")
            ))
        };
        var parsedClipNodes = new ContentModelParser<double>(new ParsingContext(), clipPage).Parse();
        var cwClip = new ContentWriter<double>(new PdfDictionary());
        cwClip.AddContent(parsedClipNodes);
        var clipWritten = Encoding.ASCII.GetString(cwClip.Complete().GetDecodedData());
        var btIdx = clipWritten.IndexOf("BT", StringComparison.Ordinal);
        var tr7Idx = clipWritten.IndexOf("7 Tr", StringComparison.Ordinal);
        var etIdx = clipWritten.IndexOf("ET", StringComparison.Ordinal);
        Assert.True(btIdx >= 0 && tr7Idx > btIdx && etIdx > tr7Idx);

        // HandleOCGs deduplication across repeated AddContent(..., doc) calls
        var doc = PdfDocument.Create();
        var ocgObj = new PdfDictionary { [PdfName.TYPE] = PdfName.OCG, [PdfName.Name] = new PdfString("Layer1") };
        var ir1 = PdfIndirectRef.Create(ocgObj);
        doc.Catalog[new PdfName("OCProperties")] = new PdfDictionary
        {
            [new PdfName("OCGs")] = new PdfArray(),
            [PdfName.D] = new PdfDictionary()
        };

        var cwDoc = new ContentWriter<double>(new PdfDictionary());
        var mcOcg = new MarkedContentGroup<double>(new MarkedContent(new PdfName("OC")) { PropList = ocgObj, OCGDefault = true })
        {
            GraphicsState = new GfxState<double>()
        };
        cwDoc.AddContent(mcOcg, doc);
        cwDoc.AddContent(mcOcg, doc);
        var ocgs = doc.Catalog.Get<PdfDictionary>(new PdfName("OCProperties"))!.Get<PdfArray>(new PdfName("OCGs"))!;
        Assert.Single(ocgs);
    }

    [Fact]
    public void ContentModelParser_Fixes_TaggedText_SCNShift_GetShiftedPattern_TextClip_CS_And_Paths()
    {
        var page = new PdfDictionary();
        var patStream = new PdfStream(
            new PdfDictionary
            {
                [new PdfName("PatternType")] = new PdfIntNumber(1),
                [new PdfName("PaintType")] = new PdfIntNumber(1),
                [new PdfName("TilingType")] = new PdfIntNumber(1)
            },
            new PdfByteArrayStreamContents(Encoding.ASCII.GetBytes("0 0 1 1 re f"))
        );
        var formDict = new PdfDictionary
        {
            [PdfName.TYPE] = PdfName.XObject,
            [PdfName.Subtype] = PdfName.Form,
            [PdfName.BBox] = new PdfArray { new PdfIntNumber(0), new PdfIntNumber(0), new PdfIntNumber(200), new PdfIntNumber(200) },
            [PdfName.Resources] = new PdfDictionary
            {
                [PdfName.Pattern] = new PdfDictionary { [new PdfName("Pat1")] = patStream }
            }
        };
        var formStream = new PdfStream(formDict, new PdfByteArrayStreamContents(
            Encoding.ASCII.GetBytes("/Pattern CS /Pat1 SCN 10 10 20 20 re B /DeviceRGB CS /DeviceRGB cs 10 10 20 20 l S")
        ));

        page[PdfName.Resources] = new PdfDictionary
        {
            [PdfName.Font] = new PdfDictionary { [new PdfName("F1")] = Standard14Font.GetHelvetica().GetPdfFont() },
            [PdfName.XObject] = new PdfDictionary { [new PdfName("Fm1")] = formStream }
        };

        var streamText =
            "BT /F1 12 Tf 1 0 0 1 10 20 Tm " +
            "/P BDC (Hello ) Tj EMC " +
            "/Span BDC (World) Tj EMC ET\n" +
            "BT /F1 12 Tf 4 Tr (Clip1) Tj 0 Tr (NotClipped) Tj 7 Tr (Clip2) Tj ET\n" +
            "q 1 0 0 1 50 60 cm /Fm1 Do Q\n" +
            "0.5 g /DeviceRGB cs 0 0 l S\n";
        page[PdfName.Contents] = new PdfStream(new PdfDictionary(), new PdfByteArrayStreamContents(Encoding.ASCII.GetBytes(streamText)));

        var parser = new ContentModelParser<double>(new ParsingContext(), page, flattenForms: true);
        var nodes = parser.Parse();

        // 1. Tagged text across BDC/EMC keeps ParseState.Text and advances World after Hello
        var groups = nodes.OfType<MarkedContentGroup<double>>().ToList();
        Assert.Equal(2, groups.Count);
        var hello = Assert.IsType<TextContent<double>>(Assert.Single(groups[0].Children));
        var world = Assert.IsType<TextContent<double>>(Assert.Single(groups[1].Children));
        Assert.True(world.LineMatrix.E > hello.LineMatrix.E, $"Expected World x ({world.LineMatrix.E}) > Hello x ({hello.LineMatrix.E})");

        // 2. Pattern in flattened Form: SCN shifted via GetShiftedPattern (null /Matrix -> Identity * formStart) and preserved PdfStream
        var paths = nodes.OfType<PathSequence<double>>().ToList();
        Assert.True(paths.Count >= 3);
        var patPath = paths[0];
        var scnOp = Assert.IsType<SCN_Op<double>>(patPath.GraphicsState.ColorStroking);
        var shiftedPatStream = Assert.IsType<PdfStream>(scnOp.Pattern);
        var mtx = shiftedPatStream.Dictionary.Get<PdfArray>(PdfName.Matrix)!;
        Assert.Equal(50.0, FPC<double>.Util.FromPdfNumber<double>((PdfNumber)mtx[4]), 6);
        Assert.Equal(60.0, FPC<double>.Util.FromPdfNumber<double>((PdfNumber)mtx[5]), 6);

        // 3. Multi-segment text clipping accumulated (4 Tr and 7 Tr only; 0 Tr excluded) & cleared on next ET
        Assert.NotNull(patPath.GraphicsState.Clipping);
        Assert.Equal(2, patPath.GraphicsState.Clipping!.OfType<TextClippingInfo<double>>().Count());

        // 4. After CS /DeviceRGB -> ColorStroking null, after cs /DeviceRGB -> Color null; c/l/v/y without 'm' entered ParseState.Paths
        var formSecondPath = paths[1];
        Assert.Null(formSecondPath.GraphicsState.ColorStroking);
        Assert.Null(formSecondPath.GraphicsState.Color);

        var lastPath = paths[^1];
        Assert.Null(lastPath.GraphicsState.Color);
        Assert.Single(lastPath.Paths);
    }

    [Fact]
    public void CachedContentMutation_MarkedContentGroup_And_ContentUtil_Fixes()
    {
        // MarkedContentGroup.Transform / TransformInitial update GraphicsState.Clipping
        var sub = new SubPath<double> { XPos = 0, YPos = 0, Operations = new List<IPathCreatingOp<double>> { new l_Op<double>(10, 10) } };
        var clipInfo = new ClippingInfo<double>(GfxMatrix<double>.Identity, new List<SubPath<double>> { sub }, false);
        var group = new MarkedContentGroup<double>(new MarkedContent(new PdfName("G")))
        {
            GraphicsState = new GfxState<double> { Clipping = new List<IClippingSection<double>> { clipInfo } }
        };
        var tx = new GfxMatrix<double>(1, 0, 0, 1, 25, 35);
        group.Transform(tx);
        Assert.Equal(25, group.GraphicsState.CTM.E);
        Assert.Equal(25, group.GraphicsState.Clipping![0].TM.E);

        var tx2 = new GfxMatrix<double>(1, 0, 0, 1, 5, 10);
        group.TransformInitial(tx2);
        Assert.Equal(30, group.GraphicsState.CTM.E);
        Assert.Equal(30, group.GraphicsState.Clipping![0].TM.E);

        // CachedContentMutation propagates parent Form GraphicsState (e.g. Color) and resets Clipping
        var formStream = new PdfStream(
            new PdfDictionary
            {
                [PdfName.TYPE] = PdfName.XObject,
                [PdfName.Subtype] = PdfName.Form,
                [PdfName.BBox] = new PdfArray { new PdfIntNumber(0), new PdfIntNumber(0), new PdfIntNumber(100), new PdfIntNumber(100) }
            },
            new PdfByteArrayStreamContents(Encoding.ASCII.GetBytes("0 0 10 10 re f"))
        );
        var mutator = new CachedContentMutation<double>(n => n);
        var fc = new FormContent<double>
        {
            Stream = formStream,
            ParentPage = new PdfDictionary(),
            GraphicsState = new GfxState<double>
            {
                CTM = GfxMatrix<double>.Identity,
                Color = new rg_Op<double>(1, 0, 0),
                ColorSpace = PdfName.DeviceRGB,
                Clipping = new List<IClippingSection<double>> { clipInfo }
            }
        };
        var mutatedNodes = mutator.Apply(new List<IContentNode<double>> { fc });
        var mutated = Assert.IsType<FormContent<double>>(Assert.Single(mutatedNodes));
        var innerParser = new ContentModelParser<double>(new ParsingContext(), new PdfDictionary(), mutated.Stream, new GfxState<double>());
        var innerNodes = innerParser.Parse();
        var innerPath = Assert.IsType<PathSequence<double>>(Assert.Single(innerNodes));
        Assert.Equal(PdfName.DeviceRGB, innerPath.GraphicsState.ColorSpace);
        Assert.NotNull(innerPath.GraphicsState.Color);

        // ContentUtil.ConvertInlineImagesToXObjs(clone: true) does not mutate original page / Resources / XObject and traverses Subtype /Form
        var nestedForm = new PdfStream(
            new PdfDictionary
            {
                [PdfName.Subtype] = PdfName.Form,
                [PdfName.BBox] = new PdfArray { new PdfIntNumber(0), new PdfIntNumber(0), new PdfIntNumber(10), new PdfIntNumber(10) }
            },
            new PdfByteArrayStreamContents(Encoding.ASCII.GetBytes("q BI /W 1 /H 1 /CS /G /BPC 8 ID \xFF EI Q"))
        );
        var origXObj = new PdfDictionary { [new PdfName("Fm")] = nestedForm };
        var origRes = new PdfDictionary { [PdfName.XObject] = origXObj };
        var origPage = new PdfDictionary
        {
            [PdfName.Resources] = origRes,
            [PdfName.Contents] = new PdfStream(new PdfDictionary(), new PdfByteArrayStreamContents(Encoding.ASCII.GetBytes("/Fm Do")))
        };

        var clonedPage = ContentUtil.ConvertInlineImagesToXObjs(new ParsingContext(), origPage, clone: true);
        Assert.NotSame(origPage, clonedPage);
        Assert.Single(origXObj);
        Assert.Same(nestedForm, origXObj[new PdfName("Fm")]);
        var clonedRes = clonedPage.Get<PdfDictionary>(PdfName.Resources)!;
        Assert.NotSame(origRes, clonedRes);
        var clonedFm = clonedRes.Get<PdfDictionary>(PdfName.XObject)!.Get<PdfStream>(new PdfName("Fm"))!;
        Assert.NotSame(nestedForm, clonedFm);
        var fmXObjs = clonedFm.Dictionary.Get<PdfDictionary>(PdfName.Resources)!.Get<PdfDictionary>(PdfName.XObject)!;
        Assert.True(fmXObjs.Count >= 1);
    }

    [Fact]
    public void CachedContentMutation_KeysOnColorState_HandlesFormMatrixBBox_And_ContentModelParserHandlesTaggedNewLine()
    {
        // 1. Two FormContent calls with identical CTM/clipping but different inherited colors must NOT collide in cache
        var formNoColor = new PdfStream(
            new PdfDictionary
            {
                [PdfName.TypeName] = PdfName.XObject,
                [PdfName.Subtype] = PdfName.Form,
                [PdfName.BBox] = new PdfArray { new PdfIntNumber(0), new PdfIntNumber(0), new PdfIntNumber(50), new PdfIntNumber(50) }
            },
            new PdfByteArrayStreamContents(Encoding.ASCII.GetBytes("0 0 10 10 re f"))
        );

        var redForm = new FormContent<double>
        {
            Stream = formNoColor,
            ParentPage = new PdfDictionary(),
            GraphicsState = new GfxState<double>
            {
                ColorSpace = PdfName.DeviceRGB,
                Color = new rg_Op<double>(1, 0, 0)
            }
        };
        var blueForm = new FormContent<double>
        {
            Stream = formNoColor,
            ParentPage = new PdfDictionary(),
            GraphicsState = new GfxState<double>
            {
                ColorSpace = PdfName.DeviceRGB,
                Color = new rg_Op<double>(0, 0, 1)
            }
        };

        var mutator = new CachedContentMutation<double>(n => n);
        var outRed = Assert.IsType<FormContent<double>>(Assert.Single(mutator.Apply(new List<IContentNode<double>> { redForm })));
        var outBlue = Assert.IsType<FormContent<double>>(Assert.Single(mutator.Apply(new List<IContentNode<double>> { blueForm })));
        Assert.NotSame(outRed.Stream, outBlue.Stream);

        var redPath = Assert.IsType<PathSequence<double>>(Assert.Single(outRed.Parse()));
        var bluePath = Assert.IsType<PathSequence<double>>(Assert.Single(outBlue.Parse()));
        Assert.Equal(1.0, Assert.IsType<sc_Op<double>>(redPath.GraphicsState.Color).colorInfo[0]);
        Assert.Equal(1.0, Assert.IsType<sc_Op<double>>(bluePath.GraphicsState.Color).colorInfo[2]);

        // 2. Form with non-identity /Matrix [1 0 0 1 50 50] and /BBox [0 0 20 20] must not double-clip in wrong space
        var matrixForm = new PdfStream(
            new PdfDictionary
            {
                [PdfName.TypeName] = PdfName.XObject,
                [PdfName.Subtype] = PdfName.Form,
                [PdfName.BBox] = new PdfArray { new PdfIntNumber(0), new PdfIntNumber(0), new PdfIntNumber(20), new PdfIntNumber(20) },
                [PdfName.Matrix] = new PdfArray
                {
                    new PdfIntNumber(1), new PdfIntNumber(0),
                    new PdfIntNumber(0), new PdfIntNumber(1),
                    new PdfIntNumber(50), new PdfIntNumber(50)
                }
            },
            new PdfByteArrayStreamContents(Encoding.ASCII.GetBytes("0 0 10 10 re f"))
        );
        var matrixFc = new FormContent<double>
        {
            Stream = matrixForm,
            ParentPage = new PdfDictionary(),
            GraphicsState = new GfxState<double>()
        };
        var captured = new List<IContentNode<double>>();
        var inspectingMutator = new CachedContentMutation<double>(n =>
        {
            captured.Add(n);
            return n;
        });
        inspectingMutator.Apply(new List<IContentNode<double>> { matrixFc });
        var capturedLeaf = Assert.IsType<PathSequence<double>>(Assert.Single(captured));
        // Only the single form BBox clipping section (transformed by /Matrix to E=50, F=50), NOT a stale [0..20, 0..20] ClipExcept
        Assert.NotNull(capturedLeaf.GraphicsState.Clipping);
        var singleClip = Assert.IsType<ClippingInfo<double>>(Assert.Single(capturedLeaf.GraphicsState.Clipping!));
        Assert.Equal(50.0, singleClip.TM.E, 4);
        Assert.Equal(50.0, singleClip.TM.F, 4);

        // 3. Mid-line marked content split followed by ' (singlequote) must return to line start x=100, not drift right
        var taggedPage = new PdfDictionary
        {
            [PdfName.Resources] = new PdfDictionary
            {
                [PdfName.Font] = new PdfDictionary { [new PdfName("F1")] = Standard14Font.GetHelvetica().GetPdfFont() }
            },
            [PdfName.Contents] = new PdfStream(
                new PdfDictionary(),
                new PdfByteArrayStreamContents(Encoding.ASCII.GetBytes(
                    "BT /F1 12 Tf 14 TL 100 700 Td (Hello ) Tj /Span BDC (World) Tj (Line2) ' EMC ET"
                ))
            )
        };
        var parsedNodes = new ContentModelParser<double>(new ParsingContext(), taggedPage).Parse();
        var spanGroup = Assert.IsType<MarkedContentGroup<double>>(parsedNodes.OfType<MarkedContentGroup<double>>().Single());
        var textNodes = spanGroup.Children.OfType<TextContent<double>>().ToList();
        Assert.Equal(2, textNodes.Count);
        Assert.Equal(100.0, textNodes[1].LineMatrix.E, 4);
        Assert.Equal(686.0, textNodes[1].LineMatrix.F, 4);
    }
}
