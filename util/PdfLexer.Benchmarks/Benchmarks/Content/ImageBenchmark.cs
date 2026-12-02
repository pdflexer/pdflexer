using BenchmarkDotNet.Attributes;
using PdfLexer.Content;
using PdfLexer.Images;
using System;
using System.IO;

namespace PdfLexer.Benchmarks.Benchmarks.Content
{
    [BenchmarkCategory("Internal", "Content")]
    public class ImageBenchmark
    {
        private byte[] _pdfBytes;

        [Params("images_1bit_grayscale.pdf", "ccitt_EndOfBlock_false.pdf", "cmykjpeg.pdf", "canvas.pdf")]
        public string TestPdf;

        [GlobalSetup]
        public void Setup()
        {
            _pdfBytes = BenchmarkCorpus.ReadPdfBytes(TestPdf);
            if (ExtractImagesPdfLexer() <= 0)
            {
                throw new InvalidOperationException($"ImageBenchmark extracted zero images for {TestPdf}.");
            }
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
    }
}
