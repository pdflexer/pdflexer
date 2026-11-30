using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using PdfLexer.Content;
using PdfLexer.DOM;
using PdfLexer.IO;
using PdfLexer.Serializers;
using Xunit;

namespace PdfLexer.Tests;

public class IoAndStreamLifetimeTests
{
    private static byte[] FlateCompressWithPngUpPredictor(byte[] raw, int columns)
    {
        // Predictor 12 = PNG Up (1 byte filter tag 0x02 per row + `columns` bytes)
        int rows = raw.Length / columns;
        var encoded = new byte[rows * (columns + 1)];
        for (int r = 0; r < rows; r++)
        {
            encoded[r * (columns + 1)] = 0x02;
            for (int c = 0; c < columns; c++)
            {
                byte prev = r > 0 ? raw[(r - 1) * columns + c] : (byte)0;
                encoded[r * (columns + 1) + 1 + c] = (byte)(raw[r * columns + c] - prev);
            }
        }
        using var ms = new MemoryStream();
        ms.WriteByte(0x78);
        ms.WriteByte(0x9C);
        using (var deflate = new DeflateStream(ms, CompressionLevel.Optimal, leaveOpen: true))
        {
            deflate.Write(encoded, 0, encoded.Length);
        }
        // Adler-32 trailer
        uint s1 = 1, s2 = 0;
        foreach (byte b in encoded)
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

    private static byte[] BuildMinimalPdfWithObject(string objBody, int objNum = 4)
    {
        var sb = new StringBuilder();
        sb.Append("%PDF-1.4\n");
        var offsets = new System.Collections.Generic.List<int>();

        void AppendObj(int num, string body)
        {
            offsets.Add(Encoding.ASCII.GetByteCount(sb.ToString()));
            sb.Append($"{num} 0 obj\n{body}\nendobj\n");
        }

        AppendObj(1, "<< /Type /Catalog /Pages 2 0 R >>");
        AppendObj(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        AppendObj(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >>");
        if (objNum == 4)
        {
            AppendObj(4, objBody);
        }

        int xrefPos = Encoding.ASCII.GetByteCount(sb.ToString());
        int totalObjs = 1 + offsets.Count;
        sb.Append($"xref\n0 {totalObjs}\n0000000000 65535 f \n");
        foreach (var off in offsets)
        {
            sb.Append($"{off:D10} 00000 n \n");
        }
        sb.Append($"trailer\n<< /Size {totalObjs} /Root 1 0 R >>\nstartxref\n{xrefPos}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }

    [Fact]
    public void MemoryMappedDataSource_Handles_ZeroByte_File_And_Disposes_On_Failure()
    {
        string temp = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(temp, Array.Empty<byte>());

            var dummyDoc = PdfDocument.Create();
            using (var ds = new MemoryMappedDataSource(dummyDoc, temp))
            {
                Assert.Equal(0, ds.TotalBytes);
                ds.GetData(ParsingContext.Current, 0, -1, out var span);
                Assert.True(span.IsEmpty);
                using var ms = new MemoryStream();
                ds.CopyData(0, 0, ms);
                Assert.Equal(0, ms.Length);
                using var s1 = ds.GetStream(ParsingContext.Current, 0);
                Assert.Equal(0, s1.Length);
                using var s2 = ds.GetDataAsStream(ParsingContext.Current, 0, 0);
                Assert.Equal(0, s2.Length);

                Assert.Throws<ArgumentOutOfRangeException>(() =>
                {
                    ds.GetData(ParsingContext.Current, -1, 1, out _);
                });
                Assert.Throws<ArgumentOutOfRangeException>(() =>
                {
                    ds.GetData(ParsingContext.Current, 0, -2, out _);
                });
                Assert.Throws<ArgumentOutOfRangeException>(() => ds.CopyData(-1, 0, ms));
                Assert.Throws<ArgumentOutOfRangeException>(() => ds.CopyData(0, -1, ms));
            }

            // PdfDocument.Open on 0-byte file opens cleanly without unhandled ArgumentException and releases handle on dispose
            using (var doc = PdfDocument.Open(temp))
            {
                Assert.Empty(doc.Pages);
            }
            File.Delete(temp);
            Assert.False(File.Exists(temp));

            // Corrupt / failing Initialize file must dispose MemoryMappedDataSource handle on failure
            var badEncrypted = Encoding.ASCII.GetBytes(
                "%PDF-1.4\n1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n" +
                "2 0 obj\n<< /Type /Pages /Kids [] /Count 0 >>\nendobj\n" +
                "3 0 obj\n<< /Filter /Standard /V 2 /R 3 /O (01234567890123456789012345678901) /U (01234567890123456789012345678901) /P -4 /Length 128 >>\nendobj\n" +
                "trailer\n<< /Root 1 0 R /Encrypt 3 0 R >>\nstartxref\n0\n%%EOF\n");
            File.WriteAllBytes(temp, badEncrypted);
            Assert.ThrowsAny<Exception>(() =>
            {
                using var _ = PdfDocument.Open(temp);
            });
            File.Delete(temp);
            Assert.False(File.Exists(temp));
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    [Fact]
    public void SubStream_InterleavedReads_And_Seek_Work_Correctly_On_MMF_And_Stream()
    {
        var payload = Encoding.ASCII.GetBytes("0123456789ABCDEFGHIJabcdefghij");
        string temp = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(temp, payload);
            var doc = PdfDocument.Create();
            using var mmf = new MemoryMappedDataSource(doc, temp);
            using var msSource = new MemoryStream(payload);
            using var sds = new StreamDataSource(doc, msSource, leaveOpen: true);

            foreach (IPdfDataSource src in new IPdfDataSource[] { mmf, sds })
            {
                using var a = src.GetDataAsStream(ParsingContext.Current, 0, 10);
                using var b = src.GetDataAsStream(ParsingContext.Current, 10, 10);

                var bufA = new byte[5];
                var bufB = new byte[5];

                Assert.Equal(5, a.Read(bufA, 0, 5));
                Assert.Equal("01234", Encoding.ASCII.GetString(bufA));

                // Reading B moves underlying FileStream/MemoryStream cursor, A must re-seek
                Assert.Equal(5, b.Read(bufB, 0, 5));
                Assert.Equal("ABCDE", Encoding.ASCII.GetString(bufB));

                Assert.Equal(5, a.Read(bufA, 0, 5));
                Assert.Equal("56789", Encoding.ASCII.GetString(bufA));
                Assert.Equal(0, a.Read(bufA, 0, 5));

                // Seek relative to End must use substream length, not baseStream length
                Assert.Equal(7, b.Seek(-3, SeekOrigin.End));
                var tailB = new byte[3];
                Assert.Equal(3, b.Read(tailB.AsSpan()));
                Assert.Equal("HIJ", Encoding.ASCII.GetString(tailB));

                // Position setter works
                b.Position = 1;
                Assert.Equal((byte)'B', b.ReadByte());
            }
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    [Fact]
    public void PdfStream_GetDecodedStream_Handles_Indirect_And_Array_DecodeParms()
    {
        byte[] raw = { 10, 20, 30, 40 };
        byte[] compressed = FlateCompressWithPngUpPredictor(raw, 2);
        string latinCompressed = Encoding.Latin1.GetString(compressed);

        // Case 1: indirect /DecodeParms on single /Filter
        var sb1 = new StringBuilder();
        sb1.Append("%PDF-1.4\n1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        sb1.Append("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");
        sb1.Append("3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents 4 0 R >>\nendobj\n");
        sb1.Append($"5 0 obj\n<< /Predictor 12 /Columns 2 >>\nendobj\n");
        sb1.Append($"4 0 obj\n<< /Length {compressed.Length} /Filter /FlateDecode /DecodeParms 5 0 R >>\nstream\n{latinCompressed}\nendstream\nendobj\n");
        sb1.Append("trailer\n<< /Root 1 0 R >>\nstartxref\n0\n%%EOF\n");
        using (var doc1 = PdfDocument.Open(Encoding.Latin1.GetBytes(sb1.ToString())))
        {
            var s = doc1.Catalog["Pages"]!.Resolve().GetAs<PdfDictionary>()["Kids"]!.Resolve().GetAs<PdfArray>()[0]
                .Resolve().GetAs<PdfDictionary>()["Contents"]!.Resolve().GetAs<PdfStream>();
            Assert.Equal(raw, s.Contents.GetDecodedData());
        }

        // Case 2: 1-element array /DecodeParms [<<...>>] with single /Filter
        var sb2 = new StringBuilder();
        sb2.Append("%PDF-1.4\n1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        sb2.Append("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");
        sb2.Append("3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents 4 0 R >>\nendobj\n");
        sb2.Append($"4 0 obj\n<< /Length {compressed.Length} /Filter /FlateDecode /DecodeParms [<< /Predictor 12 /Columns 2 >>] >>\nstream\n{latinCompressed}\nendstream\nendobj\n");
        sb2.Append("trailer\n<< /Root 1 0 R >>\nstartxref\n0\n%%EOF\n");
        using (var doc2 = PdfDocument.Open(Encoding.Latin1.GetBytes(sb2.ToString())))
        {
            var s = doc2.Pages[0].NativeObject["Contents"]!.Resolve().GetAs<PdfStream>();
            Assert.Equal(raw, s.Contents.GetDecodedData());
        }

        // Case 3: direct dict /DecodeParms with array /Filter
        var sb3 = new StringBuilder();
        sb3.Append("%PDF-1.4\n1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        sb3.Append("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");
        sb3.Append("3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents 4 0 R >>\nendobj\n");
        sb3.Append($"4 0 obj\n<< /Length {compressed.Length} /Filter [/FlateDecode] /DecodeParms << /Predictor 12 /Columns 2 >> >>\nstream\n{latinCompressed}\nendstream\nendobj\n");
        sb3.Append("trailer\n<< /Root 1 0 R >>\nstartxref\n0\n%%EOF\n");
        using (var doc3 = PdfDocument.Open(Encoding.Latin1.GetBytes(sb3.ToString())))
        {
            var s = doc3.Pages[0].NativeObject["Contents"]!.Resolve().GetAs<PdfStream>();
            Assert.Equal(raw, s.Contents.GetDecodedData());
        }

        // Case 4: indirect null inside /DecodeParms array with array /Filter [/FlateDecode]
        byte[] rawPlain = Encoding.ASCII.GetBytes("q Q");
        byte[] compPlain;
        using (var cms = new MemoryStream())
        {
            cms.WriteByte(0x78);
            cms.WriteByte(0x9C);
            using (var ds = new DeflateStream(cms, CompressionLevel.Optimal, leaveOpen: true))
                ds.Write(rawPlain, 0, rawPlain.Length);
            uint s1 = 1, s2 = 0;
            foreach (byte b in rawPlain) { s1 = (s1 + b) % 65521; s2 = (s2 + s1) % 65521; }
            uint ad = (s2 << 16) | s1;
            cms.WriteByte((byte)(ad >> 24)); cms.WriteByte((byte)(ad >> 16));
            cms.WriteByte((byte)(ad >> 8)); cms.WriteByte((byte)ad);
            compPlain = cms.ToArray();
        }
        var sb4 = new StringBuilder();
        sb4.Append("%PDF-1.4\n1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        sb4.Append("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");
        sb4.Append("3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents 4 0 R >>\nendobj\n");
        sb4.Append("5 0 obj\nnull\nendobj\n");
        sb4.Append($"4 0 obj\n<< /Length {compPlain.Length} /Filter [/FlateDecode] /DecodeParms [5 0 R] >>\nstream\n{Encoding.Latin1.GetString(compPlain)}\nendstream\nendobj\n");
        sb4.Append("trailer\n<< /Root 1 0 R >>\nstartxref\n0\n%%EOF\n");
        using (var doc4 = PdfDocument.Open(Encoding.Latin1.GetBytes(sb4.ToString())))
        {
            var s = doc4.Pages[0].NativeObject["Contents"]!.Resolve().GetAs<PdfStream>();
            Assert.Equal(rawPlain, s.Contents.GetDecodedData());
        }
    }

    private sealed class LargeReportedLengthStreamContents : PdfStreamContents
    {
        private readonly byte[] _actual;
        public LargeReportedLengthStreamContents(int reportedLength, byte[] actual)
        {
            Length = reportedLength;
            _actual = actual;
        }
        public override int Length { get; }
        public override void CopyEncodedData(Stream destination) => destination.Write(_actual, 0, _actual.Length);
        public override Stream GetEncodedData() => new MemoryStream(_actual, writable: false);
    }

    [Fact]
    public void PdfStream_GetDecodedBuffer_Handles_OverflowLength_And_ZeroBytes_And_CacheEviction()
    {
        // Spoofed Length = int.MaxValue must not overflow int in Length * 15
        var hugeContents = new LargeReportedLengthStreamContents(int.MaxValue, Encoding.ASCII.GetBytes("q Q"));
        using (var decoded = hugeContents.GetDecodedBuffer(cache: false))
        {
            Assert.Equal("q Q", Encoding.ASCII.GetString(decoded.GetData()));
        }

        // 0-byte contents
        var emptyContents = new PdfByteArrayStreamContents(Array.Empty<byte>());
        using (var decodedEmpty = emptyContents.GetDecodedBuffer(cache: false))
        {
            Assert.Equal(0, decodedEmpty.GetData().Length);
        }

        // Cache eviction disposes evicted RentedArrayContents
        DecodedStreamContents tracked;
        using (var cache = new StreamUsageBasedCache())
        {
            var c = new PdfByteArrayStreamContents(Encoding.ASCII.GetBytes("BT ET"));
            tracked = cache.GetOrDecodeBuffer(c);
            tracked.Dispose(); // release requestor ref, cache holds 1 ref
            System.Threading.Thread.Sleep(25);
            cache.CleanUnused(); // sets LastCleaned = UtcNow
            cache.CleanUnused(); // LastRead < LastCleaned -> evicts and must dispose
            Assert.Throws<ObjectDisposedException>(() => tracked.GetData().ToArray());
        }
    }

    [Fact]
    public void CommonUtil_RecursiveLoad_Preserves_Filter_And_TryFillArray_Honors_Offset()
    {
        // TryFillArray with offset > 0
        var ms = new MemoryStream(new byte[] { 10, 20, 30 });
        var target = new byte[5];
        target[0] = 1;
        target[1] = 2;
        Assert.True(ms.TryFillArray(target, 3, offset: 2));
        Assert.Equal(new byte[] { 1, 2, 10, 20, 30 }, target);

        // RecursiveLoad preserves /Filter and /DecodeParms
        var dict = new PdfDictionary
        {
            [PdfName.Filter] = PdfName.FlateDecode,
            [PdfName.DecodeParms] = new PdfDictionary { [PdfName.Columns] = new PdfIntNumber(2) }
        };
        var streamObj = new PdfStream(dict, new PdfByteArrayStreamContents(new byte[] { 0x78, 0x9C, 0x03, 0x00, 0x00, 0x00, 0x00, 0x01 })
        {
            Filters = PdfName.FlateDecode,
            DecodeParams = dict[PdfName.DecodeParms]
        });
        CommonUtil.RecursiveLoad(streamObj);
        Assert.True(streamObj.Dictionary.ContainsKey(PdfName.Filter));
        Assert.True(streamObj.Dictionary.ContainsKey(PdfName.DecodeParms));
        Assert.NotNull(streamObj.Contents.Filters);
        Assert.NotNull(streamObj.Contents.DecodeParams);
    }

    [Fact]
    public void Scanners_Dispose_Cleanly_On_Owned_Cached_And_Empty()
    {
        var ctx = ParsingContext.Current;
        using (var empty = new ContentStreamScanner(ctx, ReadOnlySpan<byte>.Empty))
        {
            Assert.False(empty.Advance());
        }
        using (var owned = new ContentStreamScanner(ctx, Encoding.ASCII.GetBytes("q 1 0 0 1 0 0 cm Q")))
        {
            Assert.True(owned.Advance());
        }
        using (var ac = new ArrayContents(Encoding.ASCII.GetBytes("q Q")))
        using (var cached = ac.GetScanner(ctx))
        {
            Assert.True(cached.Advance());
        }

        using var doc = PdfDocument.Create();
        var page = doc.AddPage();
        using (var pw = page.GetWriter())
        {
            pw.Save().LineWidth(2).Restore();
        }
        using (var ps = new PageContentScanner(ctx, page.NativeObject))
        {
            Assert.True(ps.Advance());
            // early dispose before EOF
        }
    }

    [Fact]
    public void SinglePassRedactor_WithStreamContentsCache_DoesNotDoubleDisposeBuffer()
    {
        using var doc = PdfDocument.Create();
        var page = doc.AddPage();
        using (var pw = page.GetWriter())
        {
            pw.Font(PdfLexer.Fonts.Standard14Font.GetHelvetica(), 12)
              .TextMove(72, 700)
              .Text("Secret Token")
              .EndText();
        }

        var contentsStream = page.NativeObject.Get<PdfStream>(PdfName.Contents)!;

        using var cache = new StreamContentsCache();
        var redactor = new SinglePassRedactor(doc.Context, page);
        var redacted = redactor.RedactContent(c => c.Char == 'S');
        Assert.NotNull(redacted);

        // Cache entry for the original stream must still have a live refcount and readable data
        using var after = contentsStream.Contents.GetDecodedBuffer(true);
        Assert.True(after.GetData().Length > 0);
    }

    [Fact]
    public void PdfXRefStreamContents_ZeroAndOversizedLength_RepairsWithoutEmptyOrCrash()
    {
        // Build a PDF where object 4 is larger than MaxMemorySegment=1 so StreamDataSource uses PdfXRefStreamContents
        var body = "q 1 0 0 1 10 20 cm 0 0 10 10 re f Q";
        var sbZero = new StringBuilder();
        sbZero.Append("%PDF-1.4\n");
        var offsets = new System.Collections.Generic.List<int>();
        void Add(string s) { offsets.Add(Encoding.ASCII.GetByteCount(sbZero.ToString())); sbZero.Append(s); }
        Add("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        Add("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");
        Add("3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents 4 0 R >>\nendobj\n");
        Add($"4 0 obj\n<< /Length 0 >>\nstream\n{body}\nendstream\nendobj\n");
        int xrefPos = Encoding.ASCII.GetByteCount(sbZero.ToString());
        sbZero.Append($"xref\n0 5\n0000000000 65535 f \n");
        foreach (var o in offsets) sbZero.Append($"{o:D10} 00000 n \n");
        sbZero.Append($"trailer\n<< /Size 5 /Root 1 0 R >>\nstartxref\n{xrefPos}\n%%EOF\n");

        var opts = new ParsingOptions { MaxMemorySegment = 1 };
        using (var docZero = PdfDocument.Open(new MemoryStream(Encoding.ASCII.GetBytes(sbZero.ToString())), opts))
        {
            var str = docZero.Pages[0].NativeObject.Get<PdfStream>(PdfName.Contents)!;
            using var decoded = str.Contents.GetDecodedBuffer(false);
            Assert.Equal(body, Encoding.ASCII.GetString(decoded.GetData()));
        }

        // Oversized /Length 999999 opened from file (MemoryMappedDataSource) repairs instead of throwing ArgumentOutOfRangeException
        var sbHuge = new StringBuilder();
        sbHuge.Append("%PDF-1.4\n");
        var offsetsHuge = new System.Collections.Generic.List<int>();
        void AddH(string s) { offsetsHuge.Add(Encoding.ASCII.GetByteCount(sbHuge.ToString())); sbHuge.Append(s); }
        AddH("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        AddH("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");
        AddH("3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents 4 0 R >>\nendobj\n");
        AddH($"4 0 obj\n<< /Length 999999 >>\nstream\n{body}\nendstream\nendobj\n");
        int xrefPosH = Encoding.ASCII.GetByteCount(sbHuge.ToString());
        sbHuge.Append($"xref\n0 5\n0000000000 65535 f \n");
        foreach (var o in offsetsHuge) sbHuge.Append($"{o:D10} 00000 n \n");
        sbHuge.Append($"trailer\n<< /Size 5 /Root 1 0 R >>\nstartxref\n{xrefPosH}\n%%EOF\n");

        string temp = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(temp, Encoding.ASCII.GetBytes(sbHuge.ToString()));
            using var fsHuge = new FileStream(temp, FileMode.Open, FileAccess.Read);
            using var docHuge = PdfDocument.Open(fsHuge, opts);
            var str = docHuge.Pages[0].NativeObject.Get<PdfStream>(PdfName.Contents)!;
            using var decoded = str.Contents.GetDecodedBuffer(false);
            Assert.Equal(body, Encoding.ASCII.GetString(decoded.GetData()));
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
