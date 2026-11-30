#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text;
using PdfLexer.DOM;
using PdfLexer.Serializers;
using Xunit;

namespace PdfLexer.Tests;

public class DeduplicationAndHasherTests
{
    private static PdfStream MakeForm(string content)
    {
        var dict = new PdfDictionary
        {
            [PdfName.TypeName] = PdfName.XObject,
            [PdfName.Subtype] = PdfName.Form,
            [PdfName.BBox] = new PdfArray
            {
                PdfCommonNumbers.Zero, PdfCommonNumbers.Zero,
                new PdfIntNumber(100), new PdfIntNumber(100)
            }
        };
        return new PdfStream(dict, new PdfByteArrayStreamContents(Encoding.ASCII.GetBytes(content)));
    }

    private static PdfStream MakeImage(byte[] pixels)
    {
        var dict = new PdfDictionary
        {
            [PdfName.TypeName] = PdfName.XObject,
            [PdfName.Subtype] = PdfName.Image,
            [PdfName.Width] = new PdfIntNumber(2),
            [PdfName.Height] = new PdfIntNumber(2),
            [PdfName.BitsPerComponent] = new PdfIntNumber(8),
            [PdfName.ColorSpace] = PdfName.DeviceGray
        };
        return new PdfStream(dict, new PdfByteArrayStreamContents(pixels));
    }

    [Fact]
    public void TreeHasher_Hashes_Independent_Streams_Without_Aliasing()
    {
        var hasher = new TreeHasher();
        var s1 = MakeForm("q 0.1 0.2 0.3 rg 0 0 10 10 re f Q");
        var s2 = MakeForm("q 0.9 0.8 0.7 rg 0 0 10 10 re f Q");
        var s3 = MakeForm("q 0.1 0.2 0.3 rg 0 0 10 10 re f Q");

        // Previously every hash shared the same mutated MemoryStream and returned true!
        var h1 = hasher.GetHash(s1);
        var h2 = hasher.GetHash(s2);
        var h3 = hasher.GetHash(s3);

        Assert.Equal(s1.Contents.Length, s2.Contents.Length);
        Assert.False(h1.Equals(h2));
        Assert.False(FNVStreamComparison.Default.Equals(h1, h2));
        Assert.True(h1.Equals(h3));
        Assert.True(FNVStreamComparison.Default.Equals(h1, h3));
    }

    [Fact]
    public void DeduplicateResources_DoesNotMerge_SameLengthDistinctStreams_And_MergesIdentical()
    {
        using var doc = PdfDocument.Create();
        var p1 = doc.AddPage();
        var p2 = doc.AddPage();
        var p3NoRes = doc.AddPage();

        var imgA1 = MakeImage(new byte[] { 1, 2, 3, 4 });
        var imgB = MakeImage(new byte[] { 9, 8, 7, 6 }); // same length = 4, different pixels!
        var imgA2 = MakeImage(new byte[] { 1, 2, 3, 4 }); // identical to imgA1

        p1.Resources.GetOrCreateValue<PdfDictionary>(PdfName.XObject)["Im1"] = imgA1.Indirect();
        p1.Resources.GetOrCreateValue<PdfDictionary>(PdfName.XObject)["Im2"] = imgB.Indirect();
        p2.Resources.GetOrCreateValue<PdfDictionary>(PdfName.XObject)["Im1"] = imgA2.Indirect();

        // Also indirect cs[0] in /ColorSpace
        var wp = new PdfName("WhitePoint");
        var csNameRef = PdfName.CalGray.Indirect();
        var csArr1 = new PdfArray { csNameRef, new PdfDictionary { [wp] = new PdfArray { PdfCommonNumbers.One, PdfCommonNumbers.One, PdfCommonNumbers.One } } };
        var csArr2 = new PdfArray { PdfName.CalGray.Indirect(), new PdfDictionary { [wp] = new PdfArray { PdfCommonNumbers.One, PdfCommonNumbers.One, PdfCommonNumbers.One } } };
        p1.Resources.GetOrCreateValue<PdfDictionary>(PdfName.ColorSpace)["CS1"] = csArr1.Indirect();
        p2.Resources.GetOrCreateValue<PdfDictionary>(PdfName.ColorSpace)["CS1"] = csArr2.Indirect();

        // Verify p3 initially has no /Resources entry
        Assert.False(p3NoRes.NativeObject.ContainsKey(PdfName.Resources));

        doc.DeduplicateResources();

        // Distinct same-length images must remain distinct!
        var p1X = p1.Resources.Get<PdfDictionary>(PdfName.XObject)!;
        var p2X = p2.Resources.Get<PdfDictionary>(PdfName.XObject)!;
        Assert.NotSame(p1X["Im1"]!.Resolve(), p1X["Im2"]!.Resolve());
        // Identical images must be deduplicated to the same underlying PdfStream instance
        Assert.Same(p1X["Im1"]!.Resolve(), p2X["Im1"]!.Resolve());

        // Indirect cs[0] in ColorSpace must be resolved & deduplicated
        Assert.Same(
            p1.Resources.Get<PdfDictionary>(PdfName.ColorSpace)!["CS1"]!.Resolve(),
            p2.Resources.Get<PdfDictionary>(PdfName.ColorSpace)!["CS1"]!.Resolve());

        // Page without /Resources must NOT gain an empty /Resources dictionary
        Assert.False(p3NoRes.NativeObject.ContainsKey(PdfName.Resources));
    }

    [Fact]
    public void StreamingWriter_Dedup_HandlesMultipleResources_And_DoesNotCollide()
    {
        using var src = PdfDocument.Create();
        var p1 = src.AddPage();
        var p2 = src.AddPage();

        var f1 = MakeForm("q 0 0 10 10 re f Q");
        var f2 = MakeForm("q 9 9 10 10 re f Q"); // same length, different bytes
        var f1Copy = MakeForm("q 0 0 10 10 re f Q");

        var x1 = p1.Resources.GetOrCreateValue<PdfDictionary>(PdfName.XObject);
        x1["F1"] = f1.Indirect();
        x1["F2"] = f2.Indirect();
        x1["F3"] = f1Copy.Indirect();

        var x2 = p2.Resources.GetOrCreateValue<PdfDictionary>(PdfName.XObject);
        x2["F1"] = MakeForm("q 0 0 10 10 re f Q").Indirect();
        x2["F2"] = MakeForm("q 9 9 10 10 re f Q").Indirect();

        using var ms = new MemoryStream();
        using (var sw = new StreamingWriter(ms, dedupXobj: true, inMemoryDedup: false, disposeOnComplete: false))
        {
            sw.AddPage(p1);
            sw.AddPage(p2);
            sw.Complete(new PdfDictionary(), new PdfDictionary());
        }

        using var reopened = PdfDocument.Open(ms.ToArray());
        Assert.Equal(2, reopened.Pages.Count);
        var rx1 = reopened.Pages[0].Resources.Get<PdfDictionary>(PdfName.XObject)!;
        var rx2 = reopened.Pages[1].Resources.Get<PdfDictionary>(PdfName.XObject)!;

        // F1 and F3 had identical content -> share object number
        Assert.Equal(
            reopened.GetXRef(rx1["F1"]!.Resolve())!.Value.ObjectNumber,
            reopened.GetXRef(rx1["F3"]!.Resolve())!.Value.ObjectNumber);
        // Page 2 F1 shares object with Page 1 F1
        Assert.Equal(
            reopened.GetXRef(rx1["F1"]!.Resolve())!.Value.ObjectNumber,
            reopened.GetXRef(rx2["F1"]!.Resolve())!.Value.ObjectNumber);
        // Distinct F2 does NOT alias F1
        Assert.NotEqual(
            reopened.GetXRef(rx1["F1"]!.Resolve())!.Value.ObjectNumber,
            reopened.GetXRef(rx1["F2"]!.Resolve())!.Value.ObjectNumber);
    }

    [Fact]
    public void TreeHasher_DeepDirectContainer_ThrowsPdfLexerException_NotStackOverflow()
    {
        var root = new PdfArray();
        var curr = root;
        for (int i = 0; i < 300; i++)
        {
            var next = new PdfArray();
            curr.Add(next);
            curr = next;
        }
        var hasher = new TreeHasher();
        Assert.Throws<PdfLexerException>(() => hasher.GetHash(root));
    }
}
