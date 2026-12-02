using BenchmarkDotNet.Attributes;
using PdfLexer.Content;
using System;
using System.IO;

namespace PdfLexer.Benchmarks.Benchmarks.Content
{
    [BenchmarkCategory("Internal", "Content")]
    public class RedactionBenchmark
    {
        private byte[] _pdfBytes;

        [Params("tracemonkey.pdf", "bug859204.pdf")]
        public string TestPdf;

        [GlobalSetup]
        public void Setup()
        {
            _pdfBytes = BenchmarkCorpus.ReadPdfBytes(TestPdf);
            if (RedactCharacters() <= 0 || RedactAndSave() <= 0)
            {
                throw new InvalidOperationException($"RedactionBenchmark verification failed for {TestPdf}.");
            }
        }

        [Benchmark(Baseline = true)]
        public int RedactCharacters()
        {
            int count = 0;
            using var doc = PdfDocument.Open(_pdfBytes);
            int pagesToProcess = Math.Min(5, doc.Pages.Count);
            for (int i = 0; i < pagesToProcess; i++)
            {
                var redactor = new SinglePassRedactor(doc.Context, doc.Pages[i]);
                var redacted = redactor.RedactContent(c => c.Char == 'e');
                if (redacted != null)
                {
                    count++;
                }
            }
            return count;
        }

        [Benchmark]
        public int RedactAndSave()
        {
            using var doc = PdfDocument.Open(_pdfBytes);
            using var output = PdfDocument.Create();
            int pagesToProcess = Math.Min(5, doc.Pages.Count);
            for (int i = 0; i < pagesToProcess; i++)
            {
                var redactor = new SinglePassRedactor(doc.Context, doc.Pages[i]);
                output.Pages.Add(redactor.RedactContent(c => c.Char == 'e'));
            }

            using var ms = new MemoryStream();
            output.SaveTo(ms);
            return (int)ms.Length;
        }
    }
}
