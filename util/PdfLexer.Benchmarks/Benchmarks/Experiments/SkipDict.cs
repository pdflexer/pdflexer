using BenchmarkDotNet.Attributes;
using PdfLexer.Benchmarks.Benchmarks.Core;
using PdfLexer.Parsers.Nested;
using System;
using System.Collections.Generic;
using System.Text;

namespace PdfLexer.Benchmarks.Benchmarks.Experiments
{
    [BenchmarkCategory("Experiments")]
    public class SkipDict
    {
        private readonly List<byte[]> _samples = new List<byte[]>();

        public SkipDict()
        {
            foreach (var item in DictionaryBenchmark.RawSamples)
            {
                _samples.Add(Encoding.ASCII.GetBytes(item));
            }
        }

        [Benchmark]
        public int SpanSkip()
        {
            var count = 0;
            foreach (var item in _samples)
            {
                ReadOnlySpan<byte> span = item;
                int i = 0;
                NestedUtil.AdvanceToDictEnd(span, ref i, out _);
                count += i;
            }
            return count;
        }
    }
}
