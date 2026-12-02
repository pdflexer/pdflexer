using BenchmarkDotNet.Attributes;
using PdfLexer.Content;
using PdfLexer.Content.Model;
using PdfLexer.Writing;
using System;
using System.IO;
using System.Numerics;

namespace PdfLexer.Benchmarks.Benchmarks.Content
{
    [BenchmarkCategory("Internal", "Content")]
    public class ModelBenchmark
    {
        private byte[] _pdfBytes;

        [Params("tracemonkey.pdf", "bug1669099.pdf", "issue1905.pdf")]
        public string TestPdf;

        [GlobalSetup]
        public void Setup()
        {
            _pdfBytes = BenchmarkCorpus.ReadPdfBytes(TestPdf);
            _ = ParseModelDouble();
            _ = ParseModelFloat();
            _ = ParseModelDecimal();
            if (ParseModifyAndWriteDouble() <= 0)
            {
                throw new InvalidOperationException($"ParseModifyAndWriteDouble produced empty output for {TestPdf}.");
            }
        }

        [Benchmark(Baseline = true)]
        public decimal ParseModelDouble() => ParseModel<double>();

        [Benchmark]
        public decimal ParseModelFloat() => ParseModel<float>();

        [Benchmark]
        public decimal ParseModelDecimal() => ParseModel<decimal>();

        [Benchmark]
        public int ParseModifyAndWriteDouble()
        {
            using var doc = PdfDocument.Open(_pdfBytes);
            using var outDoc = PdfDocument.Create();
            foreach (var page in doc.Pages)
            {
                var parser = new ContentModelParser<double>(doc.Context, page, true);
                var nodes = parser.Parse();
                var outPage = outDoc.AddPage();
                outPage.MediaBox = page.MediaBox;
                using var writer = new PageWriter<double>(outPage, PageWriteMode.Replace);
                writer.AddContent(nodes, outDoc);
                writer.Font(Base14.Helvetica, 8)
                    .TextMove(18, 18)
                    .Text("bm");
            }
            using var ms = new MemoryStream();
            outDoc.SaveTo(ms);
            return (int)ms.Length;
        }

        private decimal ParseModel<T>() where T : struct, IFloatingPoint<T>
        {
            T total = T.Zero;
            using var doc = PdfDocument.Open(_pdfBytes);
            foreach (var page in doc.Pages)
            {
                var parser = new ContentModelParser<T>(doc.Context, page, true);
                var val = parser.Parse();
                foreach (var item in val)
                {
                    var rect = item.GetBoundingBox();
                    total += rect.LLx;
                }
            }
            return FPC<T>.Util.ToDecimal(total);
        }
    }
}
