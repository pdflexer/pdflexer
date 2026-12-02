using BenchmarkDotNet.Attributes;
using PdfLexer.Validation;

namespace PdfLexer.Benchmarks.Benchmarks.Validation
{
    [BenchmarkCategory("Internal", "Validation")]
    public class ValidationBenchmark
    {
        private byte[] _pdfBytes;

        [Params("tracemonkey.pdf", "TAMReview.pdf", "canvas.pdf")]
        public string TestPdf;

        [GlobalSetup]
        public void Setup()
        {
            _pdfBytes = BenchmarkCorpus.ReadPdfBytes(TestPdf);
            _ = ValidateDocument();
        }

        [Benchmark(Baseline = true)]
        public int ValidateDocument()
        {
            using var doc = PdfDocument.Open(_pdfBytes);
            // Note: PdfValidator.Run() executes the library validation entry point
            // (currently a minimal pass in src/PdfLexer.Validation while full Arlington checks are disabled).
            var validator = new PdfValidator(doc, _pdfBytes.Length);
            validator.Run();
            return doc.Pages.Count + validator.Errors.Count;
        }
    }
}
