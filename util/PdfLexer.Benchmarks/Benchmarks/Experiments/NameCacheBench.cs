using BenchmarkDotNet.Attributes;
using System.Collections.Generic;
using System.Text;

namespace PdfLexer.Benchmarks.Benchmarks.Experiments
{
    [BenchmarkCategory("Experiments")]
    public class NameCacheBench
    {
        private readonly List<byte[]> _data = new List<byte[]>();

        public NameCacheBench()
        {
            var names = new[] { "/Test", "/FourFour", "/A", "/ABCD" };
            foreach (var name in names)
            {
                _data.Add(Encoding.ASCII.GetBytes(name));
            }
        }

        [Benchmark(Baseline = true)]
        public ulong ByteLoop()
        {
            ulong total = 0;
            foreach (var item in _data)
            {
                ulong result = 0;
                for (int i = 1; i < item.Length; i++)
                {
                    result += item[i];
                }
                total = unchecked(total + result);
            }
            return total;
        }

        [Benchmark]
        public ulong BitConvertered()
        {
            ulong total = 0;
            foreach (var item in _data)
            {
                ulong result = 0;
                for (int i = 1; i < item.Length; i++)
                {
                    result |= (ulong)item[i] << (8 * (i - 1));
                }
                total = unchecked(total + result);
            }
            return total;
        }
    }
}
