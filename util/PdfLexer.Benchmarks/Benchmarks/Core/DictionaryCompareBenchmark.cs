using BenchmarkDotNet.Attributes;
using PdfLexer.Parsers;
using System;
using System.Collections.Generic;
using System.Text;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokenization.Scanner;
using UglyToad.PdfPig.Tokens;

namespace PdfLexer.Benchmarks.Benchmarks.Core
{
    [BenchmarkCategory("Compare", "Core")]
    public class DictionaryCompareBenchmark
    {
        private readonly List<byte[]> _samples = new List<byte[]>();
        private readonly List<MemoryInputBytes> _pigItems = new List<MemoryInputBytes>();
        private readonly DictionaryParser _parser = new DictionaryParser(new ParsingContext());

        [GlobalSetup]
        public void Setup()
        {
            _samples.Clear();
            _pigItems.Clear();
            foreach (var item in DictionaryBenchmark.RawSamples)
            {
                var bytes = Encoding.ASCII.GetBytes(item);
                _samples.Add(bytes);
                _pigItems.Add(new MemoryInputBytes(bytes));
            }
        }

        [Benchmark(Baseline = true)]
        public int PdfLexerSpan()
        {
            int count = 0;
            foreach (var item in _samples)
            {
                count += _parser.Parse(item).Count;
            }
            return count;
        }

        [Benchmark]
        public int PdfPig()
        {
            int count = 0;
            foreach (var item in _pigItems)
            {
                item.Seek(0);
                var scanner = new CoreTokenScanner(item, usePdfDocEncoding: false, new StackDepthGuard(256));
                if (!scanner.TryReadToken<DictionaryToken>(out var result))
                {
                    throw new InvalidOperationException("PdfPig failed to parse dictionary.");
                }
                count += result.Data.Count;
            }
            return count;
        }
    }
}
