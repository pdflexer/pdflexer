using BenchmarkDotNet.Attributes;
using PdfLexer.Serializers;
using System;
using System.Collections.Generic;
using System.IO;

namespace PdfLexer.Benchmarks.Benchmarks.Document
{
    [BenchmarkCategory("Internal", "Document")]
    public class MergeBenchmark
    {
        private static readonly string[] CorpusFiles =
        {
            "tracemonkey.pdf",
            "TAMReview.pdf",
            "basicapi.pdf",
            "canvas.pdf",
            "issue925.pdf"
        };

        private readonly List<string> _paths = new List<string>();
        private readonly List<byte[]> _pdfs = new List<byte[]>();
        private int _expectedPages;

        [GlobalSetup]
        public void Setup()
        {
            BenchmarkCorpus.EnsureInitialized();
            _paths.Clear();
            _pdfs.Clear();
            _expectedPages = 0;

            foreach (var file in CorpusFiles)
            {
                var path = BenchmarkCorpus.GetPdfPath(file);
                var data = File.ReadAllBytes(path);
                _paths.Add(path);
                _pdfs.Add(data);
                using var doc = PdfDocument.Open(data);
                _expectedPages += doc.Pages.Count;
            }

            VerifyOutput(MergeInMemory());
            VerifyOutput(MergeStreaming());
            VerifyOutput(MergeStreamingDedup());
            VerifyOutput(MergeDiskMappedStreaming());
        }

        private void VerifyOutput(int byteLength)
        {
            if (byteLength <= 0)
            {
                throw new InvalidOperationException("Merge produced empty PDF output.");
            }
        }

        [Benchmark(Baseline = true)]
        public int MergeInMemory()
        {
            using var finished = PdfDocument.Create();
            var sources = new List<PdfDocument>(_pdfs.Count);
            try
            {
                foreach (var data in _pdfs)
                {
                    var doc = PdfDocument.Open(data);
                    sources.Add(doc);
                    finished.Pages.AddRange(doc.Pages);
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
        public int MergeStreaming()
        {
            using var ms = new MemoryStream();
            using var sw = new StreamingWriter(ms);
            foreach (var data in _pdfs)
            {
                using var doc = PdfDocument.Open(data);
                foreach (var page in doc.Pages)
                {
                    sw.AddPage(page);
                }
            }
            sw.Complete(new PdfDictionary());
            return (int)ms.Length;
        }

        [Benchmark]
        public int MergeStreamingDedup()
        {
            using var ms = new MemoryStream();
            using var sw = new StreamingWriter(ms, dedupXobj: true, inMemoryDedup: true);
            foreach (var data in _pdfs)
            {
                using var doc = PdfDocument.Open(data);
                foreach (var page in doc.Pages)
                {
                    sw.AddPage(page);
                }
            }
            sw.Complete(new PdfDictionary());
            return (int)ms.Length;
        }

        [Benchmark]
        public int MergeDiskMappedStreaming()
        {
            using var ms = new MemoryStream();
            using var sw = new StreamingWriter(ms);
            foreach (var path in _paths)
            {
                using var doc = PdfDocument.Open(path);
                foreach (var page in doc.Pages)
                {
                    sw.AddPage(page);
                }
            }
            sw.Complete(new PdfDictionary());
            return (int)ms.Length;
        }
    }

    [BenchmarkCategory("Internal", "Document")]
    public class MergeDedupBenchmark
    {
        private const int RepeatCount = 15;
        private readonly List<byte[]> _pdfs = new List<byte[]>();

        [GlobalSetup]
        public void Setup()
        {
            BenchmarkCorpus.EnsureInitialized();
            _pdfs.Clear();
            var canvasBytes = BenchmarkCorpus.ReadPdfBytes("canvas.pdf");
            for (int i = 0; i < RepeatCount; i++)
            {
                _pdfs.Add(canvasBytes);
            }

            int memBytes = MergeInMemory();
            int streamingBytes = MergeStreaming();
            int dedupBytes = MergeStreamingDedup();
            if (memBytes <= 0 || streamingBytes <= 0 || dedupBytes <= 0)
            {
                throw new InvalidOperationException("MergeDedupBenchmark produced empty PDF output.");
            }
            if (dedupBytes >= streamingBytes)
            {
                throw new InvalidOperationException(
                    $"Expected dedup output ({dedupBytes} bytes) to be smaller than streaming output ({streamingBytes} bytes).");
            }
            Console.WriteLine($"[MergeDedup:15x canvas.pdf] InMemory={memBytes}B, Streaming={streamingBytes}B, StreamingDedup={dedupBytes}B");
        }

        [Benchmark(Baseline = true)]
        public int MergeInMemory()
        {
            using var finished = PdfDocument.Create();
            var sources = new List<PdfDocument>(_pdfs.Count);
            try
            {
                foreach (var data in _pdfs)
                {
                    var doc = PdfDocument.Open(data);
                    sources.Add(doc);
                    finished.Pages.AddRange(doc.Pages);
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
        public int MergeStreaming()
        {
            using var ms = new MemoryStream();
            using var sw = new StreamingWriter(ms);
            foreach (var data in _pdfs)
            {
                using var doc = PdfDocument.Open(data);
                foreach (var page in doc.Pages)
                {
                    sw.AddPage(page);
                }
            }
            sw.Complete(new PdfDictionary());
            return (int)ms.Length;
        }

        [Benchmark]
        public int MergeStreamingDedup()
        {
            using var ms = new MemoryStream();
            using var sw = new StreamingWriter(ms, dedupXobj: true, inMemoryDedup: true);
            foreach (var data in _pdfs)
            {
                using var doc = PdfDocument.Open(data);
                foreach (var page in doc.Pages)
                {
                    sw.AddPage(page);
                }
            }
            sw.Complete(new PdfDictionary());
            return (int)ms.Length;
        }
    }
}
