using BenchmarkDotNet.Attributes;
using PDFiumCore;
using PdfLexer.Content;
using System;
using System.Buffers;

namespace PdfLexer.Benchmarks.Benchmarks.Text
{
    [BenchmarkCategory("Compare", "Text")]
    public class TextCompareBenchmark
    {
        private byte[] _pdfBytes;

        [Params("tracemonkey.pdf", "TAMReview.pdf", "bug1669099.pdf", "issue1905.pdf", "ArabicCIDTrueType.pdf", "freeculture.pdf")]
        public string TestPdf;

        [GlobalSetup]
        public void Setup()
        {
            BenchmarkCorpus.InitPdfium();
            _pdfBytes = BenchmarkCorpus.ReadPdfBytes(TestPdf);

            var lexer = ExtractPdfLexer();
            var pig = ExtractPdfPig();
            var pdfium = ExtractPdfiumCore();

            if (lexer.Count <= 0 || pig.Count <= 0 || pdfium.Count <= 0)
            {
                throw new InvalidOperationException(
                    $"TextCompareBenchmark zero-char failure on {TestPdf}: PdfLexer={lexer.Count}, PdfPig={pig.Count}, PDFium={pdfium.Count}");
            }

            if (pig.Count < lexer.Count * 0.2 || pdfium.Count < lexer.Count * 0.2)
            {
                throw new InvalidOperationException(
                    $"TextCompareBenchmark severe char count mismatch on {TestPdf}: PdfLexer={lexer.Count}, PdfPig={pig.Count}, PDFium={pdfium.Count}");
            }

            Console.WriteLine($"[TextCompare:{TestPdf}] PdfLexer={lexer.Count}, PdfPig={pig.Count}, PDFium={pdfium.Count}");
        }

        [Benchmark(Baseline = true)]
        public int ReadTxtPdfLexer()
        {
            return ExtractPdfLexer().Checksum;
        }

        [Benchmark]
        public int ReadTxtPdfPig()
        {
            return ExtractPdfPig().Checksum;
        }

        [Benchmark]
        public int ReadTxtPdfiumCore()
        {
            return ExtractPdfiumCore().Checksum;
        }

        private (int Count, int Checksum) ExtractPdfLexer()
        {
            int count = 0;
            int sum = 0;
            using var doc = PdfDocument.Open(_pdfBytes);
            foreach (var page in doc.Pages)
            {
                using var reader = new TextScanner(doc.Context, page);
                while (reader.Advance())
                {
                    if (reader.Glyph.MultiChar != null)
                    {
                        foreach (var c in reader.Glyph.MultiChar)
                        {
                            count++;
                            unchecked { sum += c; }
                        }
                    }
                    else
                    {
                        count++;
                        unchecked { sum += reader.Glyph.Char; }
                    }
                }
            }
            unchecked { return (count, sum + count); }
        }

        private (int Count, int Checksum) ExtractPdfPig()
        {
            int count = 0;
            int sum = 0;
            using var doc = UglyToad.PdfPig.PdfDocument.Open(_pdfBytes);
            for (var i = 0; i < doc.NumberOfPages; i++)
            {
                var pg = doc.GetPage(i + 1);
                foreach (var letter in pg.Letters)
                {
                    foreach (var c in letter.Value)
                    {
                        count++;
                        unchecked { sum += c; }
                    }
                }
            }
            unchecked { return (count, sum + count); }
        }

        private unsafe (int Count, int Checksum) ExtractPdfiumCore()
        {
            int count = 0;
            int sum = 0;
            fixed (byte* p = _pdfBytes)
            {
                var doc = fpdfview.FPDF_LoadMemDocument((IntPtr)p, _pdfBytes.Length, null);
                if (doc == null)
                {
                    throw new InvalidOperationException($"PDFium failed to load {TestPdf}.");
                }

                try
                {
                    var pgs = fpdfview.FPDF_GetPageCount(doc);
                    for (var i = 0; i < pgs; i++)
                    {
                        var pg = fpdfview.FPDF_LoadPage(doc, i);
                        var txt = fpdf_text.FPDFTextLoadPage(pg);
                        try
                        {
                            var cc = fpdf_text.FPDFTextCountChars(txt);
                            if (cc <= 0)
                            {
                                continue;
                            }

                            var buf = ArrayPool<ushort>.Shared.Rent(cc + 1);
                            try
                            {
                                int written = fpdf_text.FPDFTextGetText(txt, 0, cc, ref buf[0]);
                                int len = Math.Max(0, written - 1);
                                for (int idx = 0; idx < len; idx++)
                                {
                                    count++;
                                    unchecked { sum += buf[idx]; }
                                }
                            }
                            finally
                            {
                                ArrayPool<ushort>.Shared.Return(buf);
                            }
                        }
                        finally
                        {
                            fpdf_text.FPDFTextClosePage(txt);
                            fpdfview.FPDF_ClosePage(pg);
                        }
                    }
                }
                finally
                {
                    fpdfview.FPDF_CloseDocument(doc);
                }
            }
            unchecked { return (count, sum + count); }
        }
    }
}
