using BenchmarkDotNet.Attributes;
using PdfLexer.Content;
using System;
using System.IO;

namespace PdfLexer.Benchmarks.Benchmarks.Document
{
    [BenchmarkCategory("Internal", "Document")]
    public class EncryptedReadBenchmark
    {
        private byte[] _pdfBytes;

        [Params(
            "passwords_rc4_rev2.pdf",
            "passwords_rc4_rev3.pdf",
            "passwords_aes_128.pdf",
            "passwords_aes_256.pdf",
            "passwords_aes_256_hardened.pdf")]
        public string TestPdf;

        [GlobalSetup]
        public void Setup()
        {
            _pdfBytes = BenchmarkCorpus.ReadPdfBytes(TestPdf);
            if (OpenEncrypted() <= 0 || OpenAndReadEncryptedText() <= 0)
            {
                throw new InvalidOperationException($"EncryptedReadBenchmark failed on {TestPdf}.");
            }
        }

        [Benchmark(Baseline = true)]
        public int OpenEncrypted()
        {
            using var doc = PdfDocument.Open(_pdfBytes, new DocumentOptions { UserPass = "userpassword" });
            return doc.Pages.Count;
        }

        [Benchmark]
        public int OpenAndReadEncryptedText()
        {
            using var doc = PdfDocument.Open(_pdfBytes, new DocumentOptions { UserPass = "userpassword" });
            int total = 0;
            foreach (var page in doc.Pages)
            {
                var words = SimpleWordScanner.GetWords(doc.Context, page);
                foreach (var w in words)
                {
                    total += w.Length;
                }
            }
            return total;
        }
    }
}
