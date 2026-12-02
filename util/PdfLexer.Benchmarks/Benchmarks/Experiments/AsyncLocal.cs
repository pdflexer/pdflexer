using BenchmarkDotNet.Attributes;
using System.Threading;

namespace PdfLexer.Benchmarks.Benchmarks.Experiments
{
    [BenchmarkCategory("Experiments")]
    public class AsyncLocalBench
    {
        private static readonly AsyncLocal<object> Al = new AsyncLocal<object>();
        private readonly object _local = new object();

        public AsyncLocalBench()
        {
            Al.Value = new object();
        }

        [Benchmark(Baseline = true)]
        public object Local() => _local;

        [Benchmark]
        public object AsyncLocal() => Al.Value;
    }
}
