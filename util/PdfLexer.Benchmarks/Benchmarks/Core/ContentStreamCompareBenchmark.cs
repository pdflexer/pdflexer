using BenchmarkDotNet.Attributes;
using PdfLexer.Lexing;
using PdfLexer.Operators;
using System.Collections.Generic;
using System.Text;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokenization.Scanner;

namespace PdfLexer.Benchmarks.Benchmarks.Core
{
    [BenchmarkCategory("Compare", "Core")]
    public class ContentStreamCompareBenchmark
    {
        private readonly List<byte[]> _samples = new List<byte[]>();
        private readonly List<MemoryInputBytes> _pigItems = new List<MemoryInputBytes>();
        private readonly ParsingContext _ctx = new ParsingContext();

        [GlobalSetup]
        public void Setup()
        {
            _samples.Clear();
            _pigItems.Clear();
            var bytes = Encoding.ASCII.GetBytes(ContentStreamBenchmark.SampleContent);
            _samples.Add(bytes);
            _pigItems.Add(new MemoryInputBytes(bytes));
        }

        [Benchmark(Baseline = true)]
        public int PdfLexerParseOps()
        {
            int count = 0;
            foreach (var item in _samples)
            {
                var scanner = new ContentScanner(_ctx, item);
                while (scanner.Peek() != PdfOperatorType.EOC)
                {
                    var op = scanner.GetCurrentOperation();
                    if (op != null)
                    {
                        count++;
                    }
                    scanner.SkipCurrent();
                }
            }
            return count;
        }

        [Benchmark]
        public int PdfLexerJustScan()
        {
            int count = 0;
            foreach (var item in _samples)
            {
                var scanner = new ContentScanner(_ctx, item);
                while (scanner.Peek() != PdfOperatorType.EOC)
                {
                    scanner.SkipCurrent();
                    count++;
                }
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
                while (scanner.MoveNext())
                {
                    if (scanner.CurrentToken != null)
                    {
                        count++;
                    }
                }
            }
            return count;
        }
    }
}
