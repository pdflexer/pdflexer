#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using PdfLexer.Content;
using PdfLexer.Content.Model;
using PdfLexer.DOM;
using PdfLexer.Filters;
using PdfLexer.Fonts;
using PdfLexer.IO;
using PdfLexer.Lexing;
using PdfLexer.Operators;
using PdfLexer.Parsers;
using PdfLexer.Parsers.Structure;
using PdfLexer.Serializers;
using PdfLexer.Writing;
using Xunit;

namespace PdfLexer.Tests;

public class ProductionRegressionFixesTests
{
    private static byte[] FlateCompress(byte[] data)
    {
        using var ms = new MemoryStream();
        ms.WriteByte(0x78);
        ms.WriteByte(0x9C);
        using (var ds = new DeflateStream(ms, CompressionLevel.Optimal, leaveOpen: true))
        {
            ds.Write(data, 0, data.Length);
        }
        uint s1 = 1, s2 = 0;
        foreach (byte b in data)
        {
            s1 = (s1 + b) % 65521;
            s2 = (s2 + s1) % 65521;
        }
        uint adler = (s2 << 16) | s1;
        ms.WriteByte((byte)(adler >> 24));
        ms.WriteByte((byte)(adler >> 16));
        ms.WriteByte((byte)(adler >> 8));
        ms.WriteByte((byte)adler);
        return ms.ToArray();
    }

    [Fact]
    public void Item1_ContentUtil_ConvertInlineImagesToXObjs_KeepsFormsIndirect_And_PreservesUnchangedRefs()
    {
        using var doc = PdfDocument.Create();
        var page = doc.AddPage();

        var formWithInline = new PdfStream(
            new PdfDictionary
            {
                [PdfName.TypeName] = PdfName.XObject,
                [PdfName.Subtype] = PdfName.Form,
                [PdfName.BBox] = new PdfArray { PdfCommonNumbers.Zero, PdfCommonNumbers.Zero, new PdfIntNumber(10), new PdfIntNumber(10) }
            },
            new PdfByteArrayStreamContents(Encoding.ASCII.GetBytes("q BI /W 1 /H 1 /CS /G /BPC 8 ID \xFF EI Q")));

        var formWithoutInline = new PdfStream(
            new PdfDictionary
            {
                [PdfName.TypeName] = PdfName.XObject,
                [PdfName.Subtype] = PdfName.Form,
                [PdfName.BBox] = new PdfArray { PdfCommonNumbers.Zero, PdfCommonNumbers.Zero, new PdfIntNumber(10), new PdfIntNumber(10) }
            },
            new PdfByteArrayStreamContents(Encoding.ASCII.GetBytes("q 0 0 5 5 re f Q")));

        var changedRef = formWithInline.Indirect();
        var unchangedRef = formWithoutInline.Indirect();

        var xobjs = page.Resources.GetOrCreateValue<PdfDictionary>(PdfName.XObject);
        xobjs["FmChanged"] = changedRef;
        xobjs["FmUnchanged"] = unchangedRef;

        page.NativeObject[PdfName.Contents] = new PdfStream(
            new PdfByteArrayStreamContents(Encoding.ASCII.GetBytes("/FmChanged Do /FmUnchanged Do"))).Indirect();

        ContentUtil.ConvertInlineImagesToXObjs(doc.Context, page, clone: false);

        // Changed form must be stored as an indirect reference (never inline PdfStream)
        Assert.IsAssignableFrom<PdfIndirectRef>(xobjs["FmChanged"]);
        var updatedChanged = xobjs.Get<PdfStream>("FmChanged")!;
        var innerXObjs = updatedChanged.Dictionary.Get<PdfDictionary>(PdfName.Resources)!.Get<PdfDictionary>(PdfName.XObject)!;
        Assert.True(innerXObjs.Count >= 1);

        // Unchanged indirect form must keep its exact original indirect reference
        Assert.Same(unchangedRef, xobjs["FmUnchanged"]);
        Assert.False(formWithoutInline.Dictionary.ContainsKey(PdfName.Resources));

        // Round-trip save/reopen must succeed with no errors
        var saved = doc.Save();
        using var ctx = new ParsingContext();
        using var reopened = PdfDocument.Open(saved);
        Assert.Equal(0, ctx.ErrorCount);
        Assert.Single(reopened.Pages);
        var rxo = reopened.Pages[0].Resources.Get<PdfDictionary>(PdfName.XObject)!;
        Assert.NotNull(rxo.Get<PdfStream>("FmChanged"));
        Assert.NotNull(rxo.Get<PdfStream>("FmUnchanged"));
    }

    [Fact]
    public void Item2_CryptFilter_ExplicitFilter_UsesStreamObjectId_InsteadOfAmbientCurrentReference()
    {
        // Build a minimal V4 RC4 /CF PDF with empty user & owner password,
        // /StmF /Identity (so normal streams are unencrypted) and object 9 using explicit /Filter /Crypt /DecodeParms << /Name /MyCF >>.
        byte[] padding =
        {
            0x28, 0xBF, 0x4E, 0x5E, 0x4E, 0x75, 0x8A, 0x41, 0x64, 0x00, 0x4E, 0x56, 0xFF, 0xFA, 0x01, 0x08,
            0x2E, 0x2E, 0x00, 0xB6, 0xD0, 0x68, 0x3E, 0x80, 0x2F, 0x0C, 0xA9, 0xFE, 0x64, 0x53, 0x69, 0x7A
        };
        byte[] docId = Encoding.ASCII.GetBytes("0123456789ABCDEF");
        int permissions = -4;

        using var md5 = MD5.Create();
        // Owner key (O) for empty owner & user password (R=4, keylen=16)
        byte[] oHash = md5.ComputeHash(padding);
        for (int r = 0; r < 50; r++)
        {
            oHash = md5.ComputeHash(oHash);
        }
        byte[] oVal = (byte[])padding.Clone();
        for (int r = 0; r < 20; r++)
        {
            var rKey = new byte[16];
            for (int i = 0; i < 16; i++) rKey[i] = (byte)(oHash[i] ^ r);
            oVal = Encryption.StandardEncryption.Rc4Encrypt(rKey, oVal);
        }

        // File encryption key for empty user pass
        var keyInput = new List<byte>();
        keyInput.AddRange(padding);
        keyInput.AddRange(oVal);
        keyInput.Add((byte)(permissions & 0xFF));
        keyInput.Add((byte)((permissions >> 8) & 0xFF));
        keyInput.Add((byte)((permissions >> 16) & 0xFF));
        keyInput.Add((byte)((permissions >> 24) & 0xFF));
        keyInput.AddRange(docId);
        byte[] fileKey = md5.ComputeHash(keyInput.ToArray());
        for (int r = 0; r < 50; r++)
        {
            fileKey = md5.ComputeHash(fileKey);
        }

        // U entry (R=4)
        var uInput = new List<byte>(padding);
        uInput.AddRange(docId);
        byte[] uHash = md5.ComputeHash(uInput.ToArray());
        for (int r = 0; r < 20; r++)
        {
            var rKey = new byte[16];
            for (int i = 0; i < 16; i++) rKey[i] = (byte)(fileKey[i] ^ r);
            uHash = Encryption.StandardEncryption.Rc4Encrypt(rKey, uHash);
        }
        byte[] uVal = new byte[32];
        Array.Copy(uHash, uVal, 16);

        // Encrypt plaintext for object 9 gen 0 using RC4 per-object key
        byte[] objKeyInput = new byte[fileKey.Length + 5];
        Array.Copy(fileKey, objKeyInput, fileKey.Length);
        objKeyInput[fileKey.Length] = 9;
        objKeyInput[fileKey.Length + 1] = 0;
        objKeyInput[fileKey.Length + 2] = 0;
        objKeyInput[fileKey.Length + 3] = 0;
        objKeyInput[fileKey.Length + 4] = 0;
        byte[] obj9Key = md5.ComputeHash(objKeyInput);
        byte[] plaintext = Encoding.ASCII.GetBytes("Object9SecretStreamPayload");
        byte[] ciphertext = Encryption.StandardEncryption.Rc4Encrypt(obj9Key, plaintext);

        byte[] objKey10Input = new byte[fileKey.Length + 5];
        Array.Copy(fileKey, objKey10Input, fileKey.Length);
        objKey10Input[fileKey.Length] = 10;
        byte[] obj10Key = md5.ComputeHash(objKey10Input);
        byte[] arrayCiphertext = Encryption.StandardEncryption.Rc4Encrypt(obj10Key, FlateCompress(plaintext));

        static string ToHex(byte[] b) => "<" + BitConverter.ToString(b).Replace("-", "") + ">";

        var ms = new MemoryStream();
        void W(string s) => ms.Write(Encoding.ASCII.GetBytes(s));
        var offsets = new Dictionary<int, long>();
        void Obj(int num, Action body)
        {
            offsets[num] = ms.Position;
            W($"{num} 0 obj\n");
            body();
            W("\nendobj\n");
        }

        W("%PDF-1.6\n");
        Obj(1, () => W("<< /Type /Catalog /Pages 2 0 R >>"));
        Obj(2, () => W("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"));
        Obj(3, () => W("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /DataStream 9 0 R /DataStreamArr 10 0 R >>"));
        Obj(4, () => W(
            $"<< /Filter /Standard /V 4 /R 4 /Length 128 /P {permissions} " +
            $"/O {ToHex(oVal)} /U {ToHex(uVal)} " +
            $"/CF << /MyCF << /CFM /V2 /Length 16 >> >> /StmF /Identity /StrF /Identity >>"));
        Obj(9, () =>
        {
            W($"<< /Filter /Crypt /DecodeParms << /Name /MyCF >> /Length {ciphertext.Length} >>\nstream\n");
            ms.Write(ciphertext, 0, ciphertext.Length);
            W("\nendstream");
        });
        Obj(10, () =>
        {
            W($"<< /Filter [/Crypt /FlateDecode] /DecodeParms [<< /Name /MyCF >> null] /Length {arrayCiphertext.Length} >>\nstream\n");
            ms.Write(arrayCiphertext, 0, arrayCiphertext.Length);
            W("\nendstream");
        });

        long xrefPos = ms.Position;
        W("xref\n0 11\n0000000000 65535 f \n");
        for (int n = 1; n <= 10; n++)
        {
            if (offsets.TryGetValue(n, out var off))
                W($"{off:D10} 00000 n \n");
            else
                W("0000000000 65535 f \n");
        }
        W($"trailer\n<< /Size 11 /Root 1 0 R /Encrypt 4 0 R /ID [{ToHex(docId)} {ToHex(docId)}] >>\nstartxref\n{xrefPos}\n%%EOF\n");

        using var ctx = new ParsingContext(new ParsingOptions { Eagerness = Eagerness.Lazy });
        using var doc = PdfDocument.Open(ms.ToArray());

        // Decryption happens after GetIndirectObject restores CurrentReference to 0 (or to an unrelated ref).
        ctx.CurrentReference = XRef.GetId(77, 0);
        var streamObj = doc.Pages[0].NativeObject.Get<PdfStream>("DataStream")!;
        Assert.Equal(plaintext, streamObj.Contents.GetDecodedData());
        var streamObjArr = doc.Pages[0].NativeObject.Get<PdfStream>("DataStreamArr")!;
        Assert.Equal(plaintext, streamObjArr.Contents.GetDecodedData());
    }

    [Fact]
    public void Item3_PageContentScanner_StreamContentsCache_DoesNotDoubleDispose_WhenGetDecodedBufferThrows()
    {
        var goodStream = new PdfStream(new PdfByteArrayStreamContents(Encoding.ASCII.GetBytes("q 1 0 0 1 0 0 cm /FmBad Do Q")));
        var badForm = new PdfStream(
            new PdfDictionary
            {
                [PdfName.Subtype] = PdfName.Form,
                [PdfName.BBox] = new PdfArray { PdfCommonNumbers.Zero, PdfCommonNumbers.Zero, new PdfIntNumber(10), new PdfIntNumber(10) },
                [PdfName.Filter] = PdfName.FlateDecode
            },
            new PdfByteArrayStreamContents(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }) { Filters = PdfName.FlateDecode });

        using var cache = new StreamContentsCache();
        using var doc = PdfDocument.Create();
        var page1 = doc.AddPage();
        page1.Resources.GetOrCreateValue<PdfDictionary>(PdfName.XObject)["FmBad"] = badForm;
        page1.NativeObject[PdfName.Contents] = goodStream;

        // 1. Throw inside PushForm
        using (var ctx = new ParsingContext(new ParsingOptions { ThrowOnErrors = false }))
        using (var pcs = new PageContentScanner(ctx, page1.NativeObject, flattenForms: true))
        {
            Assert.True(pcs.Advance()); // q
            Assert.True(pcs.Advance()); // 1 0 0 1 0 0 cm
            Assert.True(pcs.Advance()); // StartForm -> q
            bool threw = false;
            try
            {
                while (pcs.Advance()) { }
            }
            catch
            {
                threw = true;
            }
            Assert.True(threw);
        }

        // goodStream's cached DecodedStreamContents must still be valid (refcount == 1 held by cache)
        using (var afterPushForm = goodStream.Contents.GetDecodedBuffer(true))
        {
            Assert.Equal("q 1 0 0 1 0 0 cm /FmBad Do Q", Encoding.ASCII.GetString(afterPushForm.GetData()));
        }

        // 2. Throw inside Advance() moving to NextStreams[0]
        var page2 = doc.AddPage();
        var goodStream2 = new PdfStream(new PdfByteArrayStreamContents(Encoding.ASCII.GetBytes("q Q")));
        var badStream2 = new PdfStream(
            new PdfDictionary { [PdfName.Filter] = PdfName.FlateDecode },
            new PdfByteArrayStreamContents(new byte[] { 0xFF, 0xFF, 0xFF }) { Filters = PdfName.FlateDecode });
        page2.NativeObject[PdfName.Contents] = new PdfArray { goodStream2, badStream2 };

        using (var ctx2 = new ParsingContext(new ParsingOptions { ThrowOnErrors = false }))
        using (var pcs2 = new PageContentScanner(ctx2, page2.NativeObject))
        {
            Assert.True(pcs2.Advance()); // q
            Assert.True(pcs2.Advance()); // Q
            bool threw2 = false;
            try
            {
                pcs2.Advance(); // fails decoding badStream2
            }
            catch
            {
                threw2 = true;
            }
            Assert.True(threw2);
        }

        using (var afterAdvance = goodStream2.Contents.GetDecodedBuffer(true))
        {
            Assert.Equal("q Q", Encoding.ASCII.GetString(afterAdvance.GetData()));
        }
    }

    [Fact]
    public void Item4_And_Item7_CachedContentMutation_TaggedNestedForm_Clipping_SMask_And_LazyFontHash()
    {
        // 1. MarkedContentGroup wrapping nested FormContent inside an outer clipped FormContent:
        //    must not throw NotSupportedException and must preserve outer clipping on both miss and hit.
        var leafForm = new PdfStream(
            new PdfDictionary
            {
                [PdfName.TypeName] = PdfName.XObject,
                [PdfName.Subtype] = PdfName.Form,
                [PdfName.BBox] = new PdfArray { PdfCommonNumbers.Zero, PdfCommonNumbers.Zero, new PdfIntNumber(100), new PdfIntNumber(100) }
            },
            new PdfByteArrayStreamContents(Encoding.ASCII.GetBytes("0 0 50 50 re f")));

        var outerForm = new PdfStream(
            new PdfDictionary
            {
                [PdfName.TypeName] = PdfName.XObject,
                [PdfName.Subtype] = PdfName.Form,
                [PdfName.BBox] = new PdfArray { PdfCommonNumbers.Zero, PdfCommonNumbers.Zero, new PdfIntNumber(100), new PdfIntNumber(100) },
                [PdfName.Resources] = new PdfDictionary
                {
                    [PdfName.XObject] = new PdfDictionary { ["FmInner"] = leafForm }
                }
            },
            new PdfByteArrayStreamContents(Encoding.ASCII.GetBytes("/Figure BDC /FmInner Do EMC")));

        var clipPath = new List<SubPath<double>>
        {
            new() { XPos = 5, YPos = 5, Operations = new List<IPathCreatingOp<double>> { new l_Op<double>(25, 25) } }
        };
        var outerClip = new List<IClippingSection<double>>
        {
            new ClippingInfo<double>(GfxMatrix<double>.Identity, clipPath, false)
        };

        var outerFc = new FormContent<double>
        {
            Stream = outerForm,
            ParentPage = new PdfDictionary(),
            GraphicsState = new GfxState<double> { Clipping = outerClip }
        };

        var mutator = new CachedContentMutation<double>(n => n);
        var missResult = Assert.IsType<FormContent<double>>(Assert.Single(mutator.Apply(new List<IContentNode<double>> { outerFc })));
        var hitResult = Assert.IsType<FormContent<double>>(Assert.Single(mutator.Apply(new List<IContentNode<double>> { outerFc })));
        Assert.Same(missResult.Stream, hitResult.Stream);

        // Verify outer clipping propagated into the inner form's rebuilt contents
        var outerChildren = missResult.Parse();
        var innerMcg = Assert.IsType<MarkedContentGroup<double>>(Assert.Single(outerChildren));
        var mutatedInnerForm = Assert.IsType<FormContent<double>>(Assert.Single(innerMcg.Children));
        var innerLeaf = Assert.IsType<PathSequence<double>>(Assert.Single(mutatedInnerForm.Parse()));
        Assert.NotNull(innerLeaf.GraphicsState.Clipping);
        Assert.True(innerLeaf.GraphicsState.Clipping!.Count >= 3); // inner BBox + outer BBox + outerClip

        // 2. Transform / TransformInitial updates ExtDict.CTM, and /SMask CTM inside mutated form stays in page space
        var smaskDict = new PdfDictionary { [PdfName.SMask] = new PdfDictionary { [PdfName.S] = PdfName.Alpha } };
        var smaskCtm = new GfxMatrix<double>(2, 0, 0, 2, 10, 20);
        var formCtm = new GfxMatrix<double>(1, 0, 0, 1, 100, 200);
        var smaskForm = new PdfStream(
            new PdfDictionary
            {
                [PdfName.TypeName] = PdfName.XObject,
                [PdfName.Subtype] = PdfName.Form,
                [PdfName.BBox] = new PdfArray { PdfCommonNumbers.Zero, PdfCommonNumbers.Zero, new PdfIntNumber(50), new PdfIntNumber(50) }
            },
            new PdfByteArrayStreamContents(Encoding.ASCII.GetBytes("0 0 10 10 re f")));

        var smaskFc = new FormContent<double>
        {
            Stream = smaskForm,
            ParentPage = new PdfDictionary(),
            GraphicsState = new GfxState<double>
            {
                CTM = formCtm,
                ExtDict = new ExtGraphicsDict<double> { CTM = smaskCtm, Dict = smaskDict }
            }
        };

        var smaskMutated = Assert.IsType<FormContent<double>>(Assert.Single(mutator.Apply(new List<IContentNode<double>> { smaskFc })));
        // Inside the form (drawn under formCtm = Translate(100, 200)), SMask effective CTM evaluated in page space by Parse() must equal smaskCtm
        var smaskLeaf = Assert.IsType<PathSequence<double>>(Assert.Single(smaskMutated.Parse()));
        Assert.NotNull(smaskLeaf.GraphicsState.ExtDict);
        var effectiveSmaskCtm = smaskLeaf.GraphicsState.ExtDict!.CTM;
        Assert.Equal(smaskCtm.A, effectiveSmaskCtm.A, 6);
        Assert.Equal(smaskCtm.D, effectiveSmaskCtm.D, 6);
        Assert.Equal(smaskCtm.E, effectiveSmaskCtm.E, 6);
        Assert.Equal(smaskCtm.F, effectiveSmaskCtm.F, 6);

        // 3. GetInheritedStateHash / InheritedStateEqual must NOT eagerly resolve lazy font dictionaries or /W arrays
        var lazyPdf =
            "%PDF-1.4\n" +
            "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n" +
            "2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n" +
            "3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >>\nendobj\n" +
            "4 0 obj\n<< /Type /Font /Subtype /Type0 /BaseFont /Test /W [1 [500 600]] >>\nendobj\n";
        using var lazyCtx = new ParsingContext(new ParsingOptions { Eagerness = Eagerness.Lazy });
        using var lazyDoc = PdfDocument.Open(Encoding.ASCII.GetBytes(lazyPdf));
        var lazyFont = lazyCtx.GetIndirectObject(lazyDoc, XRef.GetId(4, 0)).GetAs<PdfDictionary>();
        var rawW = lazyFont[new PdfName("W")];
        Assert.True(rawW.IsLazy);

        var fontFc = new FormContent<double>
        {
            Stream = leafForm,
            ParentPage = new PdfDictionary(),
            GraphicsState = new GfxState<double> { FontObject = lazyFont, FontSize = 12 }
        };
        mutator.Apply(new List<IContentNode<double>> { fontFc });
        Assert.True(rawW.IsLazy);
    }

    [Fact]
    public void Item5_CommonUtil_EnumeratePageTree_DeepAcyclicTree_DoesNotOmitPages()
    {
        using var doc = PdfDocument.Create();
        var leafPage = new PdfDictionary
        {
            [PdfName.TypeName] = PdfName.Page,
            [PdfName.MediaBox] = PageSizeHelpers.GetMediaBox(PageSize.LETTER),
            [PdfName.Contents] = new PdfStream(new PdfByteArrayStreamContents(Encoding.ASCII.GetBytes("q Q"))).Indirect()
        };

        const int depth = 200;
        PdfDictionary current = new PdfDictionary
        {
            [PdfName.TypeName] = PdfName.Pages,
            [PdfName.Count] = new PdfIntNumber(1),
            [PdfName.Kids] = new PdfArray { leafPage.Indirect() }
        };
        leafPage[PdfName.Parent] = current.Indirect();

        for (int i = 0; i < depth; i++)
        {
            var parent = new PdfDictionary
            {
                [PdfName.TypeName] = PdfName.Pages,
                [PdfName.Count] = new PdfIntNumber(1),
                [PdfName.Kids] = new PdfArray { current.Indirect() }
            };
            current[PdfName.Parent] = parent.Indirect();
            current = parent;
        }

        // Enumerate directly and via save/open round-trip
        var directPages = CommonUtil.EnumeratePageTree(current).ToList();
        Assert.Single(directPages);

        using var ms2 = new MemoryStream();
        var catalogDict = new PdfDictionary
        {
            [PdfName.TypeName] = PdfName.Catalog,
            [PdfName.Pages] = current.Indirect()
        };
        var w2 = new WritingContext(ms2);
        var cRef = w2.WriteIndirectObject(catalogDict.Indirect());
        w2.Complete(new PdfDictionary { [PdfName.Root] = cRef });

        using var opened = PdfDocument.Open(ms2.ToArray());
        Assert.Single(opened.Pages);
        var resaved = opened.Save();
        using var reopened = PdfDocument.Open(resaved);
        Assert.Single(reopened.Pages);
    }

    [Fact]
    public void Item6_FullyLoad_DeepLazyNesting_SurvivesDocumentDisposal()
    {
        // 1. 80 levels of direct nested lazy dictionaries (< MaxNestingDepth 128, but > 64 when lazy wrappers used to double-count)
        const int directLevels = 80;
        var inner = new PdfDictionary { [new PdfName("DeepKey")] = new PdfString("DeepSecret") };
        var curr = inner;
        for (int i = 0; i < directLevels; i++)
        {
            curr = new PdfDictionary { [new PdfName("Nested")] = curr };
        }

        // 2. 200-node indirect chain ending in a lazy dictionary + stream
        const int indirectChainLen = 200;
        var tail = new PdfDictionary
        {
            [new PdfName("TailValue")] = new PdfDictionary { [new PdfName("Msg")] = new PdfString("ChainEnd") },
            [new PdfName("TailStream")] = new PdfStream(new PdfByteArrayStreamContents(Encoding.ASCII.GetBytes("q Q"))).Indirect()
        };
        var chainHead = tail;
        for (int i = 0; i < indirectChainLen; i++)
        {
            var node = new PdfDictionary { [new PdfName("NextNode")] = chainHead.Indirect() };
            chainHead = node;
        }

        using var ms = new MemoryStream();
        using (var docOut = PdfDocument.Create())
        {
            docOut.Catalog[new PdfName("DeepRoot")] = curr;
            docOut.Catalog[new PdfName("ChainRoot")] = chainHead.Indirect();
            docOut.SaveTo(ms);
        }

        PdfDictionary loadedRoot;
        PdfDictionary loadedChain;
        using (var lazyCtx = new ParsingContext(new ParsingOptions { Eagerness = Eagerness.Lazy }))
        using (var doc = PdfDocument.Open(ms.ToArray()))
        {
            loadedRoot = doc.Catalog.Get<PdfDictionary>("DeepRoot")!;
            loadedChain = doc.Catalog.Get<PdfDictionary>("ChainRoot")!;
            doc.Catalog.FullyLoad();
        }

        // Document source is now disposed; traversing all direct and indirect levels must still succeed
        var probe = loadedRoot;
        for (int i = 0; i < directLevels; i++)
        {
            probe = probe.Get<PdfDictionary>("Nested")!;
        }
        Assert.Equal("DeepSecret", probe.Get<PdfString>("DeepKey")!.Value);

        var chainProbe = loadedChain;
        for (int i = 0; i < indirectChainLen; i++)
        {
            chainProbe = chainProbe.Get<PdfDictionary>("NextNode")!;
        }
        Assert.Equal("ChainEnd", chainProbe.Get<PdfDictionary>("TailValue")!.Get<PdfString>("Msg")!.Value);
        Assert.Equal("q Q", Encoding.ASCII.GetString(chainProbe.Get<PdfStream>("TailStream")!.Contents.GetDecodedData()));
    }

    [Fact]
    public void Item8_PageContentScanner_MaxFormDepth_EmitsBalancedSaveRestore()
    {
        using var doc = PdfDocument.Create();
        var form2 = new PdfStream(
            new PdfDictionary
            {
                [PdfName.Subtype] = PdfName.Form,
                [PdfName.BBox] = new PdfArray { PdfCommonNumbers.Zero, PdfCommonNumbers.Zero, new PdfIntNumber(10), new PdfIntNumber(10) }
            },
            new PdfByteArrayStreamContents(Encoding.ASCII.GetBytes("0 0 2 2 re f")));

        var form1 = new PdfStream(
            new PdfDictionary
            {
                [PdfName.Subtype] = PdfName.Form,
                [PdfName.BBox] = new PdfArray { PdfCommonNumbers.Zero, PdfCommonNumbers.Zero, new PdfIntNumber(10), new PdfIntNumber(10) },
                [PdfName.Resources] = new PdfDictionary
                {
                    [PdfName.XObject] = new PdfDictionary { ["Fm2"] = form2 }
                }
            },
            new PdfByteArrayStreamContents(Encoding.ASCII.GetBytes("q /Fm2 Do Q")));

        var page = doc.AddPage();
        page.Resources.GetOrCreateValue<PdfDictionary>(PdfName.XObject)["Fm1"] = form1;
        page.NativeObject[PdfName.Contents] = new PdfStream(new PdfByteArrayStreamContents(Encoding.ASCII.GetBytes("q /Fm1 Do Q")));

        // MaxFormDepth = 0 -> skips Fm1 without emitting an unmatched 'q'
        using (var ctx0 = new ParsingContext(new ParsingOptions { MaxFormDepth = 0, ThrowOnErrors = false }))
        using (var pcs0 = new PageContentScanner(ctx0, page.NativeObject, flattenForms: true))
        {
            var ops0 = new List<PdfOperatorType>();
            while (pcs0.Advance())
            {
                ops0.Add(pcs0.CurrentOperator);
            }
            Assert.Equal(new[] { PdfOperatorType.q, PdfOperatorType.Q }, ops0);
            Assert.Equal(1, ctx0.ErrorCount);
        }

        // MaxFormDepth = 1 -> enters Fm1, skips Fm2 cleanly with balanced q / Q
        using (var ctx1 = new ParsingContext(new ParsingOptions { MaxFormDepth = 1, ThrowOnErrors = false }))
        using (var pcs1 = new PageContentScanner(ctx1, page.NativeObject, flattenForms: true))
        {
            var ops1 = new List<PdfOperatorType>();
            while (pcs1.Advance())
            {
                ops1.Add(pcs1.CurrentOperator);
            }
            Assert.Equal(ops1.Count(x => x == PdfOperatorType.q), ops1.Count(x => x == PdfOperatorType.Q));
            Assert.Equal(1, ctx1.ErrorCount);
        }
    }

    [Fact]
    public void Item9_ObjectStream_DamagedSiblingOffset_PreservesValidObjects()
    {
        const string header = "10 0 11 999999 12 7 ";
        var body = Encoding.ASCII.GetBytes(header + "(first)(second)");
        int first = header.Length;

        foreach (bool lowMem in new[] { false, true })
        {
            var ms = new MemoryStream();
            void W(string s) => ms.Write(Encoding.ASCII.GetBytes(s));
            W("%PDF-1.5\n");
            long o1 = ms.Position; W("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
            long o2 = ms.Position; W("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");
            long o3 = ms.Position; W("3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >>\nendobj\n");
            long o4 = ms.Position;
            W($"4 0 obj\n<< /Type /ObjStm /N 3 /First {first} /Length {body.Length} >>\nstream\n");
            ms.Write(body, 0, body.Length);
            W("\nendstream\nendobj\n");

            long xstmPos = ms.Position;
            byte[] xstm =
            {
                2, 0, 0, 0, 4, 0, // obj 10 -> ObjStm 4 index 0
                2, 0, 0, 0, 4, 1, // obj 11 -> ObjStm 4 index 1 (bad offset 999999)
                2, 0, 0, 0, 4, 2  // obj 12 -> ObjStm 4 index 2
            };
            W($"5 0 obj\n<< /Type /XRef /Size 13 /W [1 4 1] /Index [10 3] /Length {xstm.Length} >>\nstream\n");
            ms.Write(xstm, 0, xstm.Length);
            W("\nendstream\nendobj\n");

            long xrefPos = ms.Position;
            W("xref\n0 5\n0000000000 65535 f \n");
            W($"{o1:D10} 00000 n \n{o2:D10} 00000 n \n{o3:D10} 00000 n \n{o4:D10} 00000 n \n");
            W($"trailer\n<< /Size 13 /Root 1 0 R /XRefStm {xstmPos} >>\nstartxref\n{xrefPos}\n%%EOF\n");

            using var ctx = new ParsingContext(new ParsingOptions { LowMemoryMode = lowMem, ThrowOnErrors = false });
            using var doc = PdfDocument.Open(ms.ToArray());

            Assert.Equal("first", ctx.GetIndirectObject(doc, XRef.GetId(10, 0)).GetAs<PdfString>().Value);
            Assert.Same(PdfNull.Value, ctx.GetIndirectObject(doc, XRef.GetId(11, 0)));
            Assert.Equal("second", ctx.GetIndirectObject(doc, XRef.GetId(12, 0)).GetAs<PdfString>().Value);
        }
    }

    [Fact]
    public void Item10_NumberFormatting_PreservesFullPrecision_And_TinyDoublesWithoutExponent()
    {
        double highPrec = 0.123456789012345;
        double tiny = 1e-20;
        double eps = double.Epsilon;

        using var ms = new MemoryStream();
        PdfOperator.Writedouble(highPrec, ms);
        var sPrec = Encoding.ASCII.GetString(ms.ToArray());
        Assert.Equal("0.123456789012345", sPrec);

        var ns = new NumberSerializer();
        using var msTiny = new MemoryStream();
        ns.WriteToStream(new PdfDoubleNumber(tiny), msTiny);
        var sTiny = Encoding.ASCII.GetString(msTiny.ToArray());
        Assert.DoesNotContain("E", sTiny, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(tiny, double.Parse(sTiny, CultureInfo.InvariantCulture));
        Assert.NotEqual("0", sTiny);

        using var msEps = new MemoryStream();
        PdfOperator.Writedouble(eps, msEps);
        var sEps = Encoding.ASCII.GetString(msEps.ToArray());
        Assert.DoesNotContain("E", sEps, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(eps, double.Parse(sEps, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Item11_PdfOperatorType_And_StrayByte0xCB_And_ContentScanner()
    {
        var data = new byte[] { 0xCB, (byte)' ', (byte)'(', (byte)'h', (byte)'i', (byte)')', (byte)' ', (byte)'T', (byte)'j' };
        var cs = new ContentScanner(new ParsingContext(), data);
        Assert.Equal(PdfOperatorType.Unknown, cs.Peek());
        cs.SkipCurrent();
        Assert.Equal(PdfOperatorType.Tj, cs.Peek());
    }

    [Fact]
    public void Item12a_DecimalParser_MalformedNumbers_LogErrorAndPreservePrefix()
    {
        var ctx = new ParsingContext(new ParsingOptions { ThrowOnErrors = false });
        var dp = new DecimalParser(ctx);

        Assert.Equal(612.0m, dp.Parse(Encoding.ASCII.GetBytes("612.0.0")).GetAs<PdfDecimalNumber>().Value);
        Assert.Equal(1.2m, dp.Parse(Encoding.ASCII.GetBytes("1.2.3")).GetAs<PdfDecimalNumber>().Value);
        Assert.Equal(-0.5m, dp.Parse(Encoding.ASCII.GetBytes("-0.5-0.3")).GetAs<PdfDecimalNumber>().Value);
        Assert.Equal(3, ctx.ErrorCount);

        var strictDp = new DecimalParser(new ParsingContext(new ParsingOptions { ThrowOnErrors = true }));
        Assert.Throws<PdfLexerException>(() => strictDp.Parse(Encoding.ASCII.GetBytes("612.0.0")));
    }

    [Fact]
    public void Item12b_XRefParser_ClassicTablePrecedence_And_CorruptXRefStmFallback()
    {
        // 1. Live classic xref entry for obj 5 must beat conflicting /XRefStm entry for obj 5
        var objStmBody = Encoding.ASCII.GetBytes("5 0 (from-xstm)");
        var ms = new MemoryStream();
        void W(string s) => ms.Write(Encoding.ASCII.GetBytes(s));
        W("%PDF-1.5\n");
        long o1 = ms.Position; W("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        long o2 = ms.Position; W("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");
        long o3 = ms.Position; W("3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >>\nendobj\n");
        long o4 = ms.Position;
        W($"4 0 obj\n<< /Type /ObjStm /N 1 /First 4 /Length {objStmBody.Length} >>\nstream\n");
        ms.Write(objStmBody, 0, objStmBody.Length);
        W("\nendstream\nendobj\n");
        long o5 = ms.Position; W("5 0 obj\n(from-classic)\nendobj\n");

        long xstmPos = ms.Position;
        byte[] xstm = { 2, 0, 0, 0, 4, 0 };
        W($"6 0 obj\n<< /Type /XRef /Size 7 /W [1 4 1] /Index [5 1] /Length {xstm.Length} >>\nstream\n");
        ms.Write(xstm, 0, xstm.Length);
        W("\nendstream\nendobj\n");

        long xrefPos = ms.Position;
        W("xref\n0 6\n0000000000 65535 f \n");
        W($"{o1:D10} 00000 n \n{o2:D10} 00000 n \n{o3:D10} 00000 n \n{o4:D10} 00000 n \n{o5:D10} 00000 n \n");
        W($"trailer\n<< /Size 7 /Root 1 0 R /XRefStm {xstmPos} >>\nstartxref\n{xrefPos}\n%%EOF\n");

        using (var doc = PdfDocument.Open(ms.ToArray()))
        {
            Assert.Equal("from-classic", doc.Context.GetIndirectObject(doc, XRef.GetId(5, 0)).GetAs<PdfString>().Value);
        }

        // 2. Broken /XRefStm must log error without discarding classic xref table entries
        var msBroken = new MemoryStream();
        void Wb(string s) => msBroken.Write(Encoding.ASCII.GetBytes(s));
        Wb("%PDF-1.5\n");
        long bo1 = msBroken.Position; Wb("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        long bo2 = msBroken.Position; Wb("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");
        long bo3 = msBroken.Position; Wb("3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 123 123] >>\nendobj\n");
        long bGarbage = msBroken.Position; Wb("not-an-xref-stream\n");
        long bXref = msBroken.Position;
        Wb("xref\n0 4\n0000000000 65535 f \n");
        Wb($"{bo1:D10} 00000 n \n{bo2:D10} 00000 n \n{bo3:D10} 00000 n \n");
        Wb($"trailer\n<< /Size 4 /Root 1 0 R /XRefStm {bGarbage} >>\nstartxref\n{bXref}\n%%EOF\n");

        using var ctx = new ParsingContext(new ParsingOptions { ThrowOnErrors = false });
        using var ds = new InMemoryDataSource(PdfDocument.Create(), msBroken.ToArray());
        var (xr, _) = new XRefParser(ctx).LoadCrossReferences(ds);
        Assert.Equal(bo3, xr[XRef.GetId(3, 0)].Offset);
        Assert.True(ctx.ErrorCount >= 1);
    }

    [Fact]
    public void Item12c_PdfString_EqualityAndHashCode_AccountForRawBytes()
    {
        var sp = new StringParser(new ParsingContext());
        var s80a = sp.Parse(Encoding.ASCII.GetBytes("<FEFF80>"));
        var s80b = sp.Parse(Encoding.ASCII.GetBytes("<FEFF80>"));
        var s81 = sp.Parse(Encoding.ASCII.GetBytes("<FEFF81>"));
        var synthetic = new PdfString("\uFFFD");

        Assert.Equal(s80a, s80b);
        Assert.True(s80a == s80b);
        Assert.Equal(s80a.GetHashCode(), s80b.GetHashCode());

        Assert.NotEqual(s80a, s81);
        Assert.False(s80a == s81);
        Assert.True(s80a != s81);

        Assert.NotEqual(s80a, synthetic);
        Assert.False(s80a == synthetic);
    }

    [Fact]
    public void Item12d_RawCopyFailure_EmitsNullInsteadOfEmptyObjectBody()
    {
        var doc = PdfDocument.Create();
        var ctx = new ParsingContext(new ParsingOptions { ThrowOnErrors = false });
        using var ds = new ObjectStreamDataSource(doc, 3, Array.Empty<byte>(), new List<int>(), 0);

        using var outMs = new MemoryStream();
        var wtx = new WritingContext(outMs);
        var entry = new XRefEntry
        {
            Type = XRefType.Compressed,
            ObjectStreamNumber = 3,
            ObjectIndex = 5, // out of range
            Reference = new XRef(10, 0),
            Source = ds
        };
        wtx.WriteExistingData(ctx, entry);
        wtx.Complete(new PdfDictionary());

        var text = Encoding.ASCII.GetString(outMs.ToArray());
        Assert.Contains("10 0 obj\nnull", text.Replace("\r\n", "\n"));
    }
}
