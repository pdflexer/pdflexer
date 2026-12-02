using BenchmarkDotNet.Attributes;
using System;
using System.Collections.Generic;
using System.Text;

namespace PdfLexer.Benchmarks.Benchmarks.Experiments
{
    [BenchmarkCategory("Experiments")]
    public class SkipWhiteBench
    {
        private static readonly string[] RawData =
        {
            "     \r \n  \r\n       \r \t \t \n \n",
            "   \r \n  \r    \n       \r    \t \t \n    \n",
            "     \r \n    \r\n       \r \t \t \n       \n",
            " \r \n  \r\n     \r \t    \t \n \n",
            " <\r \n  \r\n     \r \t    \t \n \n",
            "<               "
        };

        private static readonly byte[] Whitespace = { 0x00, 0x09, 0x0A, 0x0C, 0x0D, 0x20 };
        private readonly List<byte[]> _samples = new List<byte[]>();

        public SkipWhiteBench()
        {
            foreach (var item in RawData)
            {
                _samples.Add(Encoding.ASCII.GetBytes(item));
            }
        }

        [Benchmark(Baseline = true)]
        public int Normal()
        {
            int count = 0;
            foreach (var item in _samples)
            {
                var i = 0;
                CommonUtil.SkipWhiteSpace(item, ref i);
                count += i;
            }
            return count;
        }

        [Benchmark]
        public int LocalArray()
        {
            Span<byte> white = Whitespace;
            int count = 0;
            foreach (var item in _samples)
            {
                var i = 0;
                for (; i < item.Length; i++)
                {
                    if (white.IndexOf(item[i]) > -1)
                    {
                        continue;
                    }
                    break;
                }
                count += i;
            }
            return count;
        }
    }
}
