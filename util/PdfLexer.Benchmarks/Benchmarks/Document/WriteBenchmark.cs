using BenchmarkDotNet.Attributes;
using PdfLexer.Serializers;
using System;
using System.IO;

namespace PdfLexer.Benchmarks.Benchmarks.Document
{
    [BenchmarkCategory("Internal", "Document")]
    public class SaveRewriteBenchmark
    {
        private byte[] _data;

        [GlobalSetup]
        public void Setup()
        {
            BenchmarkCorpus.EnsureInitialized();
            _data = BenchmarkCorpus.ReadPdfBytes("tracemonkey.pdf");

            if (LazyCopy() <= 0 || LazyCopyPageTree() <= 0 || EagerCopy() <= 0 || LazyModifyAndSave() <= 0 || LazyModifyNoPagesAndSave() <= 0)
            {
                throw new InvalidOperationException("SaveRewriteBenchmark verification failed.");
            }
        }

        [Benchmark(Baseline = true)]
        public int LazyCopy()
        {
            using var ctx = new ParsingContext(new ParsingOptions { LoadPageTree = false, Eagerness = Eagerness.Lazy });
            using var doc = PdfDocument.Open(_data);
            using var ms = new MemoryStream();
            var writer = new WritingContext(ms);
            writer.Complete(doc.Trailer);
            return (int)ms.Length;
        }

        [Benchmark]
        public int LazyCopyPageTree()
        {
            using var ctx = new ParsingContext(new ParsingOptions { LoadPageTree = true, Eagerness = Eagerness.Lazy });
            using var doc = PdfDocument.Open(_data);
            using var ms = new MemoryStream();
            var writer = new WritingContext(ms);
            writer.Complete(doc.Trailer);
            return (int)ms.Length;
        }

        [Benchmark]
        public int EagerCopy()
        {
            using var ctx = new ParsingContext(new ParsingOptions { Eagerness = Eagerness.FullEager });
            using var doc = PdfDocument.Open(_data);
            using var ms = new MemoryStream();
            var writer = new WritingContext(ms);
            writer.Complete(doc.Trailer);
            return (int)ms.Length;
        }

        [Benchmark]
        public int LazyModifyAndSave()
        {
            using var ctx = new ParsingContext(new ParsingOptions { LoadPageTree = true, Eagerness = Eagerness.Lazy });
            using var doc = PdfDocument.Open(_data);
            doc.Pages[0].NativeObject[PdfName.Colors] = PdfCommonNumbers.Zero;
            using var ms = new MemoryStream();
            doc.SaveTo(ms);
            return (int)ms.Length;
        }

        [Benchmark]
        public int LazyModifyNoPagesAndSave()
        {
            using var ctx = new ParsingContext(new ParsingOptions { LoadPageTree = false, Eagerness = Eagerness.Lazy });
            using var doc = PdfDocument.Open(_data);
            doc.Trailer[PdfName.Colors] = PdfCommonNumbers.Zero;
            using var ms = new MemoryStream();
            doc.SaveTo(ms);
            return (int)ms.Length;
        }
    }

    [BenchmarkCategory("Compare", "Document")]
    public class SaveRewriteCompareBenchmark
    {
        private byte[] _data;

        [GlobalSetup]
        public void Setup()
        {
            BenchmarkCorpus.EnsureInitialized();
            _data = BenchmarkCorpus.ReadPdfBytes("TAMReview.pdf");

            if (PdfLexerLazyCopy() <= 0 || PdfLexerSaveTo() <= 0 || PdfPigCopy() <= 0 || PdfSharpCopy() <= 0)
            {
                throw new InvalidOperationException("SaveRewriteCompareBenchmark verification failed.");
            }
        }

        [Benchmark(Baseline = true)]
        public int PdfLexerLazyCopy()
        {
            using var ctx = new ParsingContext(new ParsingOptions { LoadPageTree = false, Eagerness = Eagerness.Lazy });
            using var doc = PdfDocument.Open(_data);
            using var ms = new MemoryStream();
            var writer = new WritingContext(ms);
            writer.Complete(doc.Trailer);
            return (int)ms.Length;
        }

        [Benchmark]
        public int PdfLexerSaveTo()
        {
            using var doc = PdfDocument.Open(_data);
            using var ms = new MemoryStream();
            doc.SaveTo(ms);
            return (int)ms.Length;
        }

        [Benchmark]
        public int PdfPigCopy()
        {
            using var doc = UglyToad.PdfPig.PdfDocument.Open(_data);
            using var ms = new MemoryStream();
            using var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder(ms, disposeStream: false);
            for (var i = 0; i < doc.NumberOfPages; i++)
            {
                builder.AddPage(doc, i + 1);
            }
            return builder.Build().Length;
        }

        [Benchmark]
        public int PdfSharpCopy()
        {
            using var input = new MemoryStream(_data, writable: false);
            using var doc = PdfSharp.Pdf.IO.PdfReader.Open(input, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import);
            using var output = new PdfSharp.Pdf.PdfDocument();
            for (var i = 0; i < doc.PageCount; i++)
            {
                output.AddPage(doc.Pages[i]);
            }
            using var ms = new MemoryStream();
            output.Save(ms, closeStream: false);
            return (int)ms.Length;
        }
    }
}
