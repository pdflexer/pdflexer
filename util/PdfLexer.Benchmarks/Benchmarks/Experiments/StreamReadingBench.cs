using BenchmarkDotNet.Attributes;
using PdfLexer.Benchmarks.Benchmarks.Core;
using PdfLexer.Lexing;
using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipelines;
using System.Text;

namespace PdfLexer.Benchmarks.Benchmarks.Experiments
{
    [BenchmarkCategory("Experiments")]
    public class StreamReadingBench
    {
        private readonly List<byte[]> _samples = new List<byte[]>();
        private readonly List<MemoryStream> _streams = new List<MemoryStream>();
        private readonly ParsingContext _ctx = new ParsingContext();
        private readonly StreamPipeReaderOptions _opts512 = new StreamPipeReaderOptions(bufferSize: 512, leaveOpen: true);
        private readonly StreamPipeReaderOptions _opts32 = new StreamPipeReaderOptions(bufferSize: 32, leaveOpen: true);

        public StreamReadingBench()
        {
            foreach (var item in DictionaryBenchmark.RawSamples)
            {
                var bytes = Encoding.ASCII.GetBytes(item);
                var padded = new byte[bytes.Length + 2000];
                Array.Copy(bytes, 0, padded, 0, bytes.Length);
                _samples.Add(padded);
                _streams.Add(new MemoryStream(bytes));
            }
        }

        [Benchmark(Baseline = true)]
        public int StreamPipe32()
        {
            var count = 0;
            foreach (var stream in _streams)
            {
                stream.Seek(0, SeekOrigin.Begin);
                var reader = PipeReader.Create(stream, _opts32);
                var scanner = new PipeScanner(_ctx, reader);
                scanner.Peek();
                var obj = (PdfDictionary)scanner.GetCurrentObject();
                count += obj.Count;
            }
            return count;
        }

        [Benchmark]
        public int StreamPipe512()
        {
            var count = 0;
            foreach (var stream in _streams)
            {
                stream.Seek(0, SeekOrigin.Begin);
                var reader = PipeReader.Create(stream, _opts512);
                var scanner = new PipeScanner(_ctx, reader);
                scanner.Peek();
                var obj = (PdfDictionary)scanner.GetCurrentObject();
                count += obj.Count;
            }
            return count;
        }

        [Benchmark]
        public int Span()
        {
            var count = 0;
            foreach (var dat in _samples)
            {
                var scanner = new Scanner(_ctx, dat);
                scanner.Peek();
                var obj = (PdfDictionary)scanner.GetCurrentObject();
                count += obj.Count;
            }
            return count;
        }

        [Benchmark]
        public int StreamCopySpan()
        {
            var count = 0;
            foreach (var str in _streams)
            {
                str.Seek(0, SeekOrigin.Begin);
                var buff = ArrayPool<byte>.Shared.Rent(1500);
                try
                {
                    int total = 0;
                    int read;
                    while ((read = str.Read(buff, total, 1500 - total)) > 0)
                    {
                        total += read;
                    }
                    var scanner = new Scanner(_ctx, buff);
                    scanner.Peek();
                    var obj = (PdfDictionary)scanner.GetCurrentObject();
                    count += obj.Count;
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buff);
                }
            }
            return count;
        }
    }
}
