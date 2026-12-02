using BenchmarkDotNet.Attributes;
using PdfLexer.Benchmarks.Benchmarks.Core;
using PdfLexer.Parsers;
using PdfLexer.Parsers.Nested;
using System;
using System.Collections.Generic;
using System.Text;

namespace PdfLexer.Benchmarks.Benchmarks.Experiments
{
    [BenchmarkCategory("Experiments")]
    public class SeekThenParseBench
    {
        private readonly List<byte[]> _samples = new List<byte[]>();
        private readonly DictionaryParser _parser = new DictionaryParser(new ParsingContext());

        public SeekThenParseBench()
        {
            foreach (var item in DictionaryBenchmark.RawSamples)
            {
                _samples.Add(Encoding.ASCII.GetBytes(item));
            }
        }

        [Benchmark(Baseline = true)]
        public int JustSpanParse()
        {
            var count = 0;
            foreach (var item in _samples)
            {
                var dict = _parser.Parse(item);
                count += dict.Count;
            }
            return count;
        }

        [Benchmark]
        public int ScanSpanThenParse()
        {
            var count = 0;
            foreach (var item in _samples)
            {
                ReadOnlySpan<byte> span = item;
                int i = 0;
                NestedUtil.AdvanceToDictEnd(span, ref i, out _);
                var dict = _parser.Parse(span);
                count += dict.Count + i;
            }
            return count;
        }
    }
}
