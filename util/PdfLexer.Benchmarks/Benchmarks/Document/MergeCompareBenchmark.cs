using BenchmarkDotNet.Attributes;
using PdfLexer.Serializers;
using System;
using System.Collections.Generic;
using System.IO;

namespace PdfLexer.Benchmarks.Benchmarks.Document
{
    [BenchmarkCategory("Compare", "Document")]
    public class MergeCompareBenchmark
    {
        // Note: clippath.pdf (CalGray/Indexed colorspace inputs) and franz.pdf (Type1 Differences array)
        // still throw in PdfPig 0.1.16 (calgray.pdf now passes), so this batch excludes those historical problem files.
        private static readonly string[] CorpusFiles =
        {
            "basicapi.pdf",
            "TAMReview.pdf",
            "tracemonkey.pdf",
            "canvas.pdf",
            "issue925.pdf"
        };

        private readonly List<string> _paths = new List<string>();
        private readonly List<byte[]> _pdfs = new List<byte[]>();

        [Params("Memory", "Disk")]
        public string Mode;

        [GlobalSetup]
        public void Setup()
        {
            BenchmarkCorpus.EnsureInitialized();
            _paths.Clear();
            _pdfs.Clear();

            foreach (var file in CorpusFiles)
            {
                var path = BenchmarkCorpus.GetPdfPath(file);
                _paths.Add(path);
                _pdfs.Add(File.ReadAllBytes(path));
            }

            if (MergePdfLexer() <= 0 || MergePdfLexerStreaming() <= 0 || MergePdfPig() <= 0 || MergePdfSharp() <= 0)
            {
                throw new InvalidOperationException($"MergeCompareBenchmark verification failed for Mode={Mode}.");
            }
        }

        private bool IsMemoryMode => string.Equals(Mode, "Memory", StringComparison.OrdinalIgnoreCase);

        [Benchmark(Baseline = true)]
        public int MergePdfLexer()
        {
            using var finished = PdfDocument.Create();
            var sources = new List<PdfDocument>(_pdfs.Count);
            try
            {
                if (IsMemoryMode)
                {
                    foreach (var data in _pdfs)
                    {
                        var doc = PdfDocument.Open(data);
                        sources.Add(doc);
                        finished.Pages.AddRange(doc.Pages);
                    }
                }
                else
                {
                    foreach (var path in _paths)
                    {
                        var doc = PdfDocument.Open(File.ReadAllBytes(path));
                        sources.Add(doc);
                        finished.Pages.AddRange(doc.Pages);
                    }
                }

                using var ms = new MemoryStream();
                finished.SaveTo(ms);
                return (int)ms.Length;
            }
            finally
            {
                foreach (var src in sources)
                {
                    src.Dispose();
                }
            }
        }

        [Benchmark]
        public int MergePdfLexerStreaming()
        {
            using var ms = new MemoryStream();
            using var sw = new StreamingWriter(ms);

            if (IsMemoryMode)
            {
                foreach (var data in _pdfs)
                {
                    using var doc = PdfDocument.Open(data);
                    foreach (var page in doc.Pages)
                    {
                        sw.AddPage(page);
                    }
                }
            }
            else
            {
                foreach (var path in _paths)
                {
                    using var doc = PdfDocument.Open(path);
                    foreach (var page in doc.Pages)
                    {
                        sw.AddPage(page);
                    }
                }
            }

            sw.Complete(new PdfDictionary());
            return (int)ms.Length;
        }

        [Benchmark]
        public int MergePdfPig()
        {
            using var finished = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
            if (IsMemoryMode)
            {
                foreach (var data in _pdfs)
                {
                    using var doc = UglyToad.PdfPig.PdfDocument.Open(data);
                    for (var i = 0; i < doc.NumberOfPages; i++)
                    {
                        finished.AddPage(doc, i + 1);
                    }
                }
            }
            else
            {
                foreach (var path in _paths)
                {
                    using var doc = UglyToad.PdfPig.PdfDocument.Open(path);
                    for (var i = 0; i < doc.NumberOfPages; i++)
                    {
                        finished.AddPage(doc, i + 1);
                    }
                }
            }

            return finished.Build().Length;
        }

        [Benchmark]
        public int MergePdfSharp()
        {
            using var finished = new PdfSharp.Pdf.PdfDocument();
            if (IsMemoryMode)
            {
                foreach (var data in _pdfs)
                {
                    using var inputStream = new MemoryStream(data, writable: false);
                    using var doc = PdfSharp.Pdf.IO.PdfReader.Open(inputStream, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import);
                    for (var i = 0; i < doc.PageCount; i++)
                    {
                        finished.AddPage(doc.Pages[i]);
                    }
                }
            }
            else
            {
                foreach (var path in _paths)
                {
                    using var doc = PdfSharp.Pdf.IO.PdfReader.Open(path, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import);
                    for (var i = 0; i < doc.PageCount; i++)
                    {
                        finished.AddPage(doc.Pages[i]);
                    }
                }
            }

            using var ms = new MemoryStream();
            finished.Save(ms, closeStream: false);
            return (int)ms.Length;
        }
    }
}
