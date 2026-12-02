using BenchmarkDotNet.Attributes;
using PDFiumCore;
using PdfLexer.Content;
using System;
using System.Buffers;
using System.Runtime.InteropServices;

namespace PdfLexer.Benchmarks.Benchmarks.Text
{
    [BenchmarkCategory("Compare", "Text")]
    public class WordCompareBenchmark
    {
        private byte[] _pdfBytes;

        [Params("tracemonkey.pdf", "TAMReview.pdf", "bug1669099.pdf")]
        public string TestPdf;

        [GlobalSetup]
        public void Setup()
        {
            BenchmarkCorpus.InitPdfium();
            _pdfBytes = BenchmarkCorpus.ReadPdfBytes(TestPdf);

            int lexer = WordsPdfLexer();
            int pig = WordsPdfPig();
            int pdfium = WordsPdfiumCore();
            if (lexer <= 0 || pig <= 0 || pdfium <= 0)
            {
                throw new InvalidOperationException(
                    $"WordCompareBenchmark zero-word failure on {TestPdf}: PdfLexer={lexer}, PdfPig={pig}, PDFium={pdfium}");
            }
        }

        [Benchmark(Baseline = true)]
        public int WordsPdfLexer()
        {
            int chars = 0;
            using var doc = PdfDocument.Open(_pdfBytes);
            foreach (var page in doc.Pages)
            {
                using var reader = new SimpleWordScanner(doc.Context, page);
                while (reader.Advance())
                {
                    unchecked { chars += reader.CurrentWord.Length; }
                }
            }
            return chars;
        }

        [Benchmark]
        public int WordsPdfPig()
        {
            int chars = 0;
            using var doc = UglyToad.PdfPig.PdfDocument.Open(_pdfBytes);
            for (var i = 0; i < doc.NumberOfPages; i++)
            {
                var pg = doc.GetPage(i + 1);
                foreach (var word in pg.GetWords())
                {
                    unchecked { chars += word.Text.Length; }
                }
            }
            return chars;
        }

        [Benchmark]
        public unsafe int WordsPdfiumCore()
        {
            int chars = 0;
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

                            var buf = ArrayPool<char>.Shared.Rent(cc + 1);
                            try
                            {
                                ref ushort dst = ref MemoryMarshal.Cast<char, ushort>(buf.AsSpan())[0];
                                int written = fpdf_text.FPDFTextGetText(txt, 0, cc, ref dst);
                                int len = Math.Max(0, written - 1);
                                var span = buf.AsSpan(0, len);
                                int idx = 0;
                                while (idx < span.Length)
                                {
                                    while (idx < span.Length && char.IsWhiteSpace(span[idx]))
                                    {
                                        idx++;
                                    }
                                    int start = idx;
                                    while (idx < span.Length && !char.IsWhiteSpace(span[idx]))
                                    {
                                        idx++;
                                    }
                                    if (idx > start)
                                    {
                                        unchecked { chars += idx - start; }
                                    }
                                }
                            }
                            finally
                            {
                                ArrayPool<char>.Shared.Return(buf);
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
            return chars;
        }
    }
}
