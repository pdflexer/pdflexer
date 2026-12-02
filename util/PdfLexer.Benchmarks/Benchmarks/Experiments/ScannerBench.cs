using BenchmarkDotNet.Attributes;
using PdfLexer.Content;

namespace PdfLexer.Benchmarks.Benchmarks.Experiments
{
    [BenchmarkCategory("Experiments")]
    public class ScannerBenchmark
    {
        private byte[] _pdfBytes;

        [Params("bug1669099.pdf")]
        public string TestPdf;

        [GlobalSetup]
        public void Setup()
        {
            _pdfBytes = BenchmarkCorpus.ReadPdfBytes(TestPdf);
        }

        [Benchmark(Baseline = true)]
        public int V1()
        {
            int chars = 0;
            using var doc = PdfDocument.Open(_pdfBytes);
            foreach (var page in doc.Pages)
            {
                using var reader = new PageContentScanner(doc.Context, page);
                while (reader.Advance())
                {
                    unchecked { chars += (int)reader.CurrentOperator; }
                }
            }
            return chars;
        }

        [Benchmark]
        public int V2()
        {
            int chars = 0;
            using var doc = PdfDocument.Open(_pdfBytes);
            foreach (var page in doc.Pages)
            {
                using var reader = new PageContentScanner(doc.Context, page);
                while (reader.Advance())
                {
                    unchecked { chars += (int)reader.CurrentOperator; }
                }
            }
            return chars;
        }
    }
}
