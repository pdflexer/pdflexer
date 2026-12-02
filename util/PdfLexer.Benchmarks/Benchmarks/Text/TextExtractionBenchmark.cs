using BenchmarkDotNet.Attributes;
using PdfLexer.Content;
using System;
using PdfTextScanner = PdfLexer.Content.TextScanner;

namespace PdfLexer.Benchmarks.Benchmarks.Text
{
    [BenchmarkCategory("Internal", "Text")]
    public class TextExtractionBenchmark
    {
        private byte[] _pdfBytes;

        [Params("tracemonkey.pdf", "TAMReview.pdf", "bug1669099.pdf", "ArabicCIDTrueType.pdf")]
        public string TestPdf;

        [GlobalSetup]
        public void Setup()
        {
            _pdfBytes = BenchmarkCorpus.ReadPdfBytes(TestPdf);

            if (TextScanner() <= 0 ||
                WordScanner() <= 0 ||
                StructuredTextRaw() <= 0 ||
                StructuredTextDeduplicated() <= 0 ||
                StructuredTextDocstrum() <= 0)
            {
                throw new InvalidOperationException($"TextExtractionBenchmark produced zero output for {TestPdf}.");
            }
        }

        [Benchmark(Baseline = true)]
        public int TextScanner()
        {
            int count = 0;
            using var doc = PdfDocument.Open(_pdfBytes);
            foreach (var page in doc.Pages)
            {
                using var reader = new PdfTextScanner(doc.Context, page);
                while (reader.Advance())
                {
                    if (reader.Glyph.MultiChar != null)
                    {
                        count += reader.Glyph.MultiChar.Length;
                    }
                    else
                    {
                        count++;
                    }
                }
            }
            return count;
        }

        [Benchmark]
        public int WordScanner()
        {
            int chars = 0;
            using var doc = PdfDocument.Open(_pdfBytes);
            foreach (var page in doc.Pages)
            {
                using var reader = new SimpleWordScanner(doc.Context, page);
                while (reader.Advance())
                {
                    chars += reader.CurrentWord.Length;
                }
            }
            return chars;
        }

        [Benchmark]
        public int StructuredTextRaw()
        {
            int chars = 0;
            using var doc = PdfDocument.Open(_pdfBytes);
            foreach (var page in doc.Pages)
            {
                var structured = page.GetStructuredText(doc.Context);
                chars += structured.Characters.Count + structured.Lines.Count;
            }
            return chars;
        }

        [Benchmark]
        public int StructuredTextDeduplicated()
        {
            int chars = 0;
            using var doc = PdfDocument.Open(_pdfBytes);
            foreach (var page in doc.Pages)
            {
                var structured = page.GetStructuredText(doc.Context, new StructuredTextOptions
                {
                    Mode = StructuredTextMode.Deduplicated
                });
                chars += structured.Characters.Count + structured.DeduplicatedLines.Count;
            }
            return chars;
        }

        [Benchmark]
        public int StructuredTextDocstrum()
        {
            int chars = 0;
            using var doc = PdfDocument.Open(_pdfBytes);
            foreach (var page in doc.Pages)
            {
                var structured = page.GetStructuredText(doc.Context, new StructuredTextOptions
                {
                    Grouper = new DocstrumLikeStructuredTextGrouper()
                });
                chars += structured.Characters.Count + structured.Lines.Count;
            }
            return chars;
        }
    }
}
