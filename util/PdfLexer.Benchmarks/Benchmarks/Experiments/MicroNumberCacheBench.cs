using BenchmarkDotNet.Attributes;
using System;
using System.Buffers.Text;
using System.Collections.Generic;
using System.Text;

namespace PdfLexer.Benchmarks.Benchmarks.Experiments
{
    [BenchmarkCategory("Experiments")]
    public class MicroCacheBench
    {
        private readonly List<byte[]> _samples = new List<byte[]>();
        private readonly ParsingContext _cacher = new ParsingContext(new ParsingOptions { CacheNumbers = true });
        private readonly ParsingContext _noCacher = new ParsingContext(new ParsingOptions { CacheNumbers = false });

        public MicroCacheBench()
        {
            var rnd = new Random(42);
            for (var i = 0; i < 20_000; i++)
            {
                _samples.Add(Encoding.ASCII.GetBytes(rnd.Next(0, 9999999).ToString()));
            }
        }

        [Benchmark(Baseline = true)]
        public int Utf8Parse()
        {
            var count = 0;
            foreach (var item in _samples)
            {
                if (!Utf8Parser.TryParse(item, out int value, out _))
                {
                    throw new ApplicationException();
                }
                unchecked { count += value; }
            }
            return count;
        }

        [Benchmark]
        public int Cached()
        {
            var count = 0;
            foreach (var item in _samples)
            {
                count = unchecked(count + _cacher.NumberParser.Parse(item));
            }
            return count;
        }

        [Benchmark]
        public int NoCached()
        {
            var count = 0;
            foreach (var item in _samples)
            {
                count = unchecked(count + _noCacher.NumberParser.Parse(item));
            }
            return count;
        }
    }
}
