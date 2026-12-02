using BenchmarkDotNet.Attributes;
using PdfLexer.Serializers;
using System;
using System.IO;

namespace PdfLexer.Benchmarks.Benchmarks.Document
{
    [BenchmarkCategory("Compare", "Document")]
    public class SplitCompareBenchmark
    {
        private byte[] _mergedPdf;

        [GlobalSetup]
        public void Setup()
        {
            BenchmarkCorpus.EnsureInitialized();
            // Build a multi-page input from tracked PDFs verified across PdfLexer, PdfPig, and PdfSharp.
            using var merged = PdfDocument.Create();
            var inputs = new[] { "TAMReview.pdf", "basicapi.pdf" };
            var docs = new PdfDocument[inputs.Length];
            try
            {
                for (int i = 0; i < inputs.Length; i++)
                {
                    docs[i] = PdfDocument.Open(BenchmarkCorpus.ReadPdfBytes(inputs[i]));
                    merged.Pages.AddRange(docs[i].Pages);
                }
                _mergedPdf = merged.Save();
            }
            finally
            {
                foreach (var d in docs)
                {
                    d?.Dispose();
                }
            }

            if (SplitPdfLexer() <= 0 || SplitPdfLexerStreaming() <= 0 || SplitPdfPig() <= 0 || SplitPdfSharp() <= 0)
            {
                throw new InvalidOperationException("SplitCompareBenchmark verification failed.");
            }
        }

        [Benchmark(Baseline = true)]
        public int SplitPdfLexer()
        {
            int totalBytes = 0;
            using var doc = PdfDocument.Open(_mergedPdf);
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
        public int SplitPdfLexerStreaming()
        {
            int totalBytes = 0;
            using var doc = PdfDocument.Open(_mergedPdf);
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
        public int SplitPdfPig()
        {
            int totalBytes = 0;
            using var doc = UglyToad.PdfPig.PdfDocument.Open(_mergedPdf);
            for (var i = 0; i < doc.NumberOfPages; i++)
            {
                using var output = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
                output.AddPage(doc, i + 1);
                totalBytes += output.Build().Length;
            }
            return totalBytes;
        }

        [Benchmark]
        public int SplitPdfSharp()
        {
            int totalBytes = 0;
            using var input = new MemoryStream(_mergedPdf, writable: false);
            using var doc = PdfSharp.Pdf.IO.PdfReader.Open(input, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import);
            for (var i = 0; i < doc.PageCount; i++)
            {
                using var output = new PdfSharp.Pdf.PdfDocument();
                output.Version = doc.Version;
                output.AddPage(doc.Pages[i]);
                using var ms = new MemoryStream();
                output.Save(ms, closeStream: false);
                totalBytes += (int)ms.Length;
            }
            return totalBytes;
        }
    }
}
