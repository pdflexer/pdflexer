using BenchmarkDotNet.Attributes;
using PdfLexer.Parsers;
using System;
using System.Collections.Generic;
using System.Text;

namespace PdfLexer.Benchmarks.Benchmarks.Core
{
    [BenchmarkCategory("Internal", "Core")]
    public class StringBenchmark
    {
        private static readonly string[] RawData =
        {
            @"(D:20210111115333-05'00')",
            @"(RUBIKA::PDF\(F\)\nPX\(D\)\n)",
            @"(iTextSharp 4.1.6 by 1T3XT)",
            "(Strings may contain newlines\r\nand such.)",
            "(Strings may contain balanced parentheses () and special characters (*!*&}^% and so on).)",
            "(this string (contains nested (two levels)) parentheses)",
            "(this string <contains>)"
        };

        private static readonly byte[] SkipSample =
            Encoding.ASCII.GetBytes("(        )                                                                                 ");

        private readonly List<byte[]> _samples = new List<byte[]>();
        private readonly List<PdfString> _results = new List<PdfString>(10);
        private readonly StringParser _parser = new StringParser(new ParsingContext());

        [GlobalSetup]
        public void Setup()
        {
            _samples.Clear();
            foreach (var item in RawData)
            {
                _samples.Add(Encoding.ASCII.GetBytes(item));
            }
        }

        [Benchmark(Baseline = true)]
        public int SpanString()
        {
            _results.Clear();
            foreach (var item in _samples)
            {
                _results.Add(_parser.Parse(item));
            }
            return _results.Count;
        }

        [Benchmark]
        public int AdvancePastLiteral()
        {
            var total = 0;
            ReadOnlySpan<byte> data = SkipSample;
            for (int i = 0; i < _samples.Count; i++)
            {
                var pos = 0;
                StringParser.AdvancePastStringLiteral(data, ref pos);
                total += pos;
            }
            return total;
        }

        [Benchmark]
        public int AdvancePastLiteralLong()
        {
            var total = 0;
            ReadOnlySpan<byte> data = SkipSample;
            for (int i = 0; i < _samples.Count; i++)
            {
                var pos = 0;
                StringParser.AdvancePastStringLiteralLong(data, ref pos);
                total += pos;
            }
            return total;
        }
    }
}
