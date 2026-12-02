using BenchmarkDotNet.Attributes;
using PdfLexer.DOM;
using PdfLexer.Writing;
using System;
using System.IO;

namespace PdfLexer.Benchmarks.Benchmarks.Writing
{
    [BenchmarkCategory("Internal", "Writing")]
    public class PdfCreationBenchmark
    {
        private const int PageCount = 10;

        [GlobalSetup]
        public void Setup()
        {
            VerifyPdf(CreateMultiPagePdf());
            VerifyPdf(CreateTaggedPdfWithOutlines());
        }

        private static void VerifyPdf(int byteLength)
        {
            if (byteLength <= 0)
            {
                throw new InvalidOperationException("PdfCreationBenchmark produced empty PDF output.");
            }
        }

        [Benchmark(Baseline = true)]
        public int CreateMultiPagePdf()
        {
            using var doc = PdfDocument.Create();
            for (int p = 0; p < PageCount; p++)
            {
                var page = doc.AddPage();
                using var writer = page.GetWriter<double>();
                writer.Font(Base14.HelveticaBold, 14)
                    .TextMove(72, 740)
                    .Text($"PdfLexer Creation Benchmark — Page {p + 1}");

                writer.Font(Base14.Helvetica, 10)
                    .TextMove(72, 710);
                for (int line = 0; line < 18; line++)
                {
                    writer.Text($"Line {line + 1:00}: Measuring ContentWriter text and vector emission throughput across {PageCount} generated pages.")
                        .NewLine();
                }

                writer.Save()
                    .SetFillRGB(0.15, 0.35, 0.70)
                    .Rect(72, 220, 468, 28)
                    .Fill()
                    .SetStrokingRGB(0.10, 0.10, 0.10)
                    .LineWidth(1.25)
                    .MoveTo(72, 190)
                    .LineTo(540, 190)
                    .Circle(120, 140, 24)
                    .Stroke()
                    .Restore();
            }

            using var ms = new MemoryStream();
            doc.SaveTo(ms);
            return (int)ms.Length;
        }

        [Benchmark]
        public int CreateTaggedPdfWithOutlines()
        {
            using var doc = PdfDocument.Create();
            var outlines = new PdfLexer.DOM.OutlineBuilder();
            var part = doc.Structure.AddPart("Benchmark Document");

            for (int p = 0; p < PageCount; p++)
            {
                var page = doc.AddPage();
                var section = part.AddSection($"Section {p + 1}");
                var heading = section.AddHeader(1, $"Section {p + 1}");
                var paragraph = section.AddParagraph($"Body {p + 1}");
                heading.CreateBookmark($"Section {p + 1}", outlines);

                using var writer = page.GetWriter<double>();
                writer.Font(Base14.HelveticaBold, 14).TextMove(72, 740);
                writer.BeginMarkedContent(heading.GetNode());
                writer.Text($"Section {p + 1}: Tagged Structure & Outlines");
                writer.EndMarkedContent();

                writer.Font(Base14.Helvetica, 10).TextMove(72, 710);
                writer.BeginMarkedContent(paragraph.GetNode());
                for (int line = 0; line < 16; line++)
                {
                    writer.Text($"Tagged paragraph line {line + 1:00} linked via MCID and StructParent entry.")
                        .NewLine();
                }
                writer.EndMarkedContent();

                writer.BeginArtifact(PdfName.Pagination);
                writer.Save()
                    .SetStrokingRGB(0.4, 0.4, 0.4)
                    .LineWidth(0.75)
                    .MoveTo(72, 60)
                    .LineTo(540, 60)
                    .Stroke()
                    .Restore();
                writer.EndMarkedContent();
            }

            doc.Outlines = outlines.GetRoot();
            using var ms = new MemoryStream();
            doc.SaveTo(ms);
            return (int)ms.Length;
        }
    }
}
