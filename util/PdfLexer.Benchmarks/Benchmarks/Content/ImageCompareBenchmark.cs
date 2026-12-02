using BenchmarkDotNet.Attributes;
using PDFiumCore;
using PdfLexer.Content;
using PdfLexer.Images;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using System;
using System.Collections.Generic;
using System.IO;

namespace PdfLexer.Benchmarks.Benchmarks.Content
{
    [BenchmarkCategory("Compare", "Content")]
    public class ImageCompareBenchmark
    {
        private static readonly Dictionary<string, string> OptionalImgsMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["1bit_decode_gray"] = "2HgjgtHf1xlffjXZOOBi0g.pdf",
            ["ccitt_1"] = "2eHFKUx4drRxfDdv1P_d7g.pdf",
            ["4bit_indexed_rgb"] = "4xll9c7JnKbQTu2ri5NxJw.pdf",
            ["8bit_rgb"] = "41hB3b8_0gw2tJfzaFLXWg.pdf"
        };

        private byte[] _pdfBytes;

        [Params("images_1bit_grayscale.pdf", "ccitt_EndOfBlock_false.pdf", "cmykjpeg.pdf", "canvas.pdf")]
        public string TestPdf;

        [GlobalSetup]
        public void Setup()
        {
            BenchmarkCorpus.InitPdfium();
            _pdfBytes = LoadPdfOrOptionalImgs(TestPdf);

            int lexer = ExtractImagesPdfLexer();
            int pdfium = ExtractImagesPdfiumCore();
            if (lexer <= 0 || pdfium <= 0)
            {
                throw new InvalidOperationException(
                    $"ImageCompareBenchmark zero-image failure on {TestPdf}: PdfLexer={lexer}, PDFium={pdfium}");
            }
        }

        private static byte[] LoadPdfOrOptionalImgs(string name)
        {
            var optionalDir = BenchmarkCorpus.TryGetOptionalImgsDir();
            if (optionalDir != null && OptionalImgsMap.TryGetValue(name, out var mapped))
            {
                var optPath = Path.Combine(optionalDir, mapped);
                if (File.Exists(optPath))
                {
                    return File.ReadAllBytes(optPath);
                }
            }

            return BenchmarkCorpus.ReadPdfBytes(name);
        }

        [Benchmark(Baseline = true)]
        public int ExtractImagesPdfLexer()
        {
            int totalWidth = 0;
            using var doc = PdfDocument.Open(_pdfBytes);
            foreach (var page in doc.Pages)
            {
                using var reader = new ImageScanner(doc.Context, page);
                while (reader.Advance())
                {
                    if (reader.TryGetImage(out var img))
                    {
                        using var imageSharp = img.GetImageSharp(doc.Context);
                        unchecked { totalWidth += imageSharp.Width; }
                    }
                    else
                    {
                        throw new InvalidOperationException($"PdfLexer failed to decode image in {TestPdf}.");
                    }
                }
            }
            return totalWidth;
        }

        [Benchmark]
        public unsafe int ExtractImagesPdfiumCore()
        {
            int totalWidth = 0;
            fixed (byte* ap = _pdfBytes)
            {
                var doc = fpdfview.FPDF_LoadMemDocument((IntPtr)ap, _pdfBytes.Length, null);
                if (doc == null)
                {
                    throw new InvalidOperationException($"PDFium failed to load {TestPdf}.");
                }

                try
                {
                    var pgs = fpdfview.FPDF_GetPageCount(doc);
                    for (var p = 0; p < pgs; p++)
                    {
                        var pg = fpdfview.FPDF_LoadPage(doc, p);
                        try
                        {
                            var count = fpdf_edit.FPDFPageCountObjects(pg);
                            for (var i = 0; i < count; i++)
                            {
                                var obj = fpdf_edit.FPDFPageGetObject(pg, i);
                                ProcessObject(obj, ref totalWidth);
                            }
                        }
                        finally
                        {
                            fpdfview.FPDF_ClosePage(pg);
                        }
                    }
                }
                finally
                {
                    fpdfview.FPDF_CloseDocument(doc);
                }
            }
            return totalWidth;
        }

        private static void ProcessObject(FpdfPageobjectT obj, ref int totalWidth)
        {
            var type = fpdf_edit.FPDFPageObjGetType(obj);
            if (type == (int)PdfiumObjType.FPDF_PAGEOBJ_FORM)
            {
                var c = fpdf_edit.FPDFFormObjCountObjects(obj);
                for (var i = 0; i < c; i++)
                {
                    var child = fpdf_edit.FPDFFormObjGetObject(obj, (ushort)i);
                    ProcessObject(child, ref totalWidth);
                }
            }
            else if (type == (int)PdfiumObjType.FPDF_PAGEOBJ_IMAGE)
            {
                HandleSingleImage(obj, ref totalWidth);
            }
        }

        private static void HandleSingleImage(FpdfPageobjectT obj, ref int totalWidth)
        {
            var bmp = fpdf_edit.FPDFImageObjGetBitmap(obj);
            if (bmp == null)
            {
                return;
            }

            try
            {
                var w = fpdfview.FPDFBitmapGetWidth(bmp);
                var h = fpdfview.FPDFBitmapGetHeight(bmp);
                var stride = fpdfview.FPDFBitmapGetStride(bmp);
                var fmt = fpdfview.FPDFBitmapGetFormat(bmp);
                var ptr = fpdfview.FPDFBitmapGetBuffer(bmp);
                if (w <= 0 || h <= 0 || ptr == IntPtr.Zero)
                {
                    return;
                }

                switch (fmt)
                {
                    case 1:
                    case 2:
                    case 3:
                        using (var img = CreateManagedImageByFmt(ptr, w, h, stride, fmt))
                        {
                            unchecked { totalWidth += img.Width; }
                        }
                        break;
                    case 4:
                        using (var img = CreateManagedImageByFmt(ptr, w, h, stride, fmt))
                        {
                            unchecked { totalWidth += img.Width; }
                        }
                        break;
                    default:
                        throw new NotSupportedException($"Unsupported PDFium bitmap format {fmt}.");
                }
            }
            finally
            {
                fpdfview.FPDFBitmapDestroy(bmp);
            }
        }

        private static unsafe Image<Bgra32> CreateManagedImageByFmt(IntPtr ptr, int width, int height, int strideBytes, int fmt)
        {
            var bpp = fmt switch
            {
                1 => 1,
                2 => 3,
                3 => 4,
                4 => 4,
                _ => throw new NotSupportedException($"Bitmap format {fmt} not supported.")
            };

            var span = new ReadOnlySpan<byte>(ptr.ToPointer(), strideBytes * height);
            var img = new Image<Bgra32>(width, height);

            for (var y = 0; y < height; y++)
            {
                var rowStart = strideBytes * y;
                for (var x = 0; x < width; x++)
                {
                    var offset = rowStart + x * bpp;
                    img[x, y] = fmt switch
                    {
                        1 => new Bgra32(span[offset], span[offset], span[offset], 255),
                        2 or 3 => new Bgra32(span[offset + 2], span[offset + 1], span[offset], 255),
                        4 => new Bgra32(span[offset + 2], span[offset + 1], span[offset], span[offset + 3]),
                        _ => default
                    };
                }
            }
            return img;
        }

        private enum PdfiumObjType
        {
            FPDF_PAGEOBJ_UNKNOWN = 0,
            FPDF_PAGEOBJ_TEXT = 1,
            FPDF_PAGEOBJ_PATH = 2,
            FPDF_PAGEOBJ_IMAGE = 3,
            FPDF_PAGEOBJ_SHADING = 4,
            FPDF_PAGEOBJ_FORM = 5
        }
    }
}
