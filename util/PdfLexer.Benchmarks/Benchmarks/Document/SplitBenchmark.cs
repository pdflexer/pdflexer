using BenchmarkDotNet.Attributes;
using PdfLexer.Serializers;
using System;
using System.IO;

namespace PdfLexer.Benchmarks.Benchmarks.Document
{
    [BenchmarkCategory("Internal", "Document")]
    public class SplitBenchmark
    {
        private byte[] _pdfBytes;

        [GlobalSetup]
        public void Setup()
        {
            BenchmarkCorpus.EnsureInitialized();
            _pdfBytes = BenchmarkCorpus.ReadPdfBytes("TAMReview.pdf");

            if (SplitInMemory() <= 0 || SplitStreaming() <= 0 || SplitFromStream() <= 0)
            {
                throw new InvalidOperationException("SplitBenchmark verification failed.");
            }
        }

        [Benchmark(Baseline = true)]
        public int SplitInMemory()
        {
            int totalBytes = 0;
            using var doc = PdfDocument.Open(_pdfBytes);
            for (var i = 0; i < doc.Pages.Count; i++)
            {
                using var output = PdfDocument.Create();
                output.Pages.Add(doc.Pages[i]);
                using var ms = new MemoryStream();
                output.SaveTo(ms);
                totalBytes += (int)ms.Length;
            }
            return totalBytes;
        }

        [Benchmark]
        public int SplitStreaming()
        {
            int totalBytes = 0;
            using var doc = PdfDocument.Open(_pdfBytes);
            for (var i = 0; i < doc.Pages.Count; i++)
            {
                using var ms = new MemoryStream();
                using var sw = new StreamingWriter(ms);
                sw.AddPage(doc.Pages[i]);
                sw.Complete(new PdfDictionary());
                totalBytes += (int)ms.Length;
            }
            return totalBytes;
        }

        [Benchmark]
        public int SplitFromStream()
        {
            int totalBytes = 0;
            using var input = new MemoryStream(_pdfBytes, writable: false);
            using var doc = PdfDocument.Open(input);
            for (var i = 0; i < doc.Pages.Count; i++)
            {
                using var output = PdfDocument.Create();
                output.Pages.Add(doc.Pages[i]);
                using var ms = new MemoryStream();
                output.SaveTo(ms);
                totalBytes += (int)ms.Length;
            }
            return totalBytes;
        }
    }
}
