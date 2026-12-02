using BenchmarkDotNet.Attributes;
using System;
using System.Collections.Generic;
using System.IO;

namespace PdfLexer.Benchmarks.Benchmarks.Core
{
    [BenchmarkCategory("Internal", "Core")]
    public class OpenAndReadBenchmark
    {
        private static readonly string[] CorpusFiles =
        {
            "tracemonkey.pdf",
            "TAMReview.pdf",
            "basicapi.pdf"
        };

        private readonly List<string> _paths = new List<string>();
        private readonly List<byte[]> _bytes = new List<byte[]>();

        [GlobalSetup]
        public void Setup()
        {
            BenchmarkCorpus.EnsureInitialized();
            _paths.Clear();
            _bytes.Clear();

            foreach (var file in CorpusFiles)
            {
                var path = BenchmarkCorpus.GetPdfPath(file);
                _paths.Add(path);
                _bytes.Add(File.ReadAllBytes(path));
            }

            if (OpenLazyMemory() <= 0 || OpenEagerMemory() <= 0 || OpenDiskMapped() <= 0)
            {
                throw new InvalidOperationException("OpenAndReadBenchmark verification failed.");
            }
        }

        [Benchmark(Baseline = true)]
        public int OpenLazyMemory()
        {
            int visited = 0;
            foreach (var data in _bytes)
            {
                using var doc = PdfDocument.Open(data);
                visited += TraversePages(doc);
            }
            return visited;
        }

        [Benchmark]
        public int OpenEagerMemory()
        {
            int visited = 0;
            foreach (var data in _bytes)
            {
                using var ctx = new ParsingContext(new ParsingOptions { Eagerness = Eagerness.FullEager });
                using var doc = PdfDocument.Open(data);
                visited += TraversePages(doc);
            }
            return visited;
        }

        [Benchmark]
        public int OpenLazyStream()
        {
            int visited = 0;
            foreach (var data in _bytes)
            {
                using var ms = new MemoryStream(data, writable: false);
                using var doc = PdfDocument.Open(ms);
                visited += TraversePages(doc);
            }
            return visited;
        }

        [Benchmark]
        public int OpenDiskReadBytes()
        {
            int visited = 0;
            foreach (var path in _paths)
            {
                var data = File.ReadAllBytes(path);
                using var doc = PdfDocument.Open(data);
                visited += TraversePages(doc);
            }
            return visited;
        }

        [Benchmark]
        public int OpenDiskFileStream()
        {
            int visited = 0;
            foreach (var path in _paths)
            {
                using var fs = File.OpenRead(path);
                using var doc = PdfDocument.Open(fs);
                visited += TraversePages(doc);
            }
            return visited;
        }

        [Benchmark]
        public int OpenDiskMapped()
        {
            int visited = 0;
            foreach (var path in _paths)
            {
                using var doc = PdfDocument.Open(path);
                visited += TraversePages(doc);
            }
            return visited;
        }

        private static int TraversePages(PdfDocument doc)
        {
            var visited = new HashSet<PdfDictionary>();
            foreach (var page in doc.Pages)
            {
                RecurseDict(page.NativeObject, visited);
            }
            return visited.Count;
        }

        private static void RecurseDict(PdfDictionary dict, HashSet<PdfDictionary> visited)
        {
            if (!visited.Add(dict))
            {
                return;
            }

            foreach (var item in dict)
            {
                var resolved = item.Value.Resolve();
                if (resolved.Type == PdfObjectType.DictionaryObj)
                {
                    RecurseDict((PdfDictionary)resolved, visited);
                }
            }
        }
    }
}
