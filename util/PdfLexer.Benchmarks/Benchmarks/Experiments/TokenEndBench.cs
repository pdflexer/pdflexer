using BenchmarkDotNet.Attributes;
using PdfLexer.Benchmarks.Benchmarks.Core;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using System.Text;

namespace PdfLexer.Benchmarks.Benchmarks.Experiments
{
    [BenchmarkCategory("Experiments")]
    public class TokenEndBench
    {
        private readonly List<byte[]> _samples = new List<byte[]>();

        private static readonly byte[] TokenTerms256 =
        {
            0x00, 0x09, 0x0A, 0x0C, 0x0D, 0x20,
            (byte)'(', (byte)')', (byte)'<', (byte)'>', (byte)'[', (byte)']', (byte)'{', (byte)'}', (byte)'/', (byte)'%',
            (byte)'+', (byte)'-', (byte)'.', 48, 49, 50, 51, 52, 53, 54, 55, 56, 57, 57, 57, 57
        };

        [GlobalSetup]
        public void Setup()
        {
            _samples.Clear();
            foreach (var item in DictionaryBenchmark.RawSamples)
            {
                _samples.Add(Encoding.ASCII.GetBytes(item + item + item));
            }
        }

        [Benchmark(Baseline = true)]
        public int AllOrs()
        {
            int count = 0;
            foreach (var item in _samples)
            {
                ReadOnlySpan<byte> data = item;
                int loc = 0;
                while (loc < data.Length)
                {
                    int start = loc;
                    CommonUtil.ScanTokenEnd(data, ref loc);
                    if (loc == start) { loc++; }
                    count++;
                }
            }
            return count;
        }

        [Benchmark]
        public int Index()
        {
            int count = 0;
            foreach (var item in _samples)
            {
                ReadOnlySpan<byte> data = item;
                int loc = 0;
                while (loc < data.Length)
                {
                    int start = loc;
                    CommonUtil.ScanTokenEnd2(data, ref loc);
                    if (loc == start) { loc++; }
                    count++;
                }
            }
            return count;
        }

        [Benchmark]
        public int Avx()
        {
            int count = 0;
            foreach (var item in _samples)
            {
                ReadOnlySpan<byte> data = item;
                int loc = 0;
                while (loc < data.Length)
                {
                    int start = loc;
                    ScanTokenEndAvx(data, ref loc);
                    if (loc == start) { loc++; }
                    count++;
                }
            }
            return count;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static unsafe void ScanTokenEndAvx(ReadOnlySpan<byte> bytes, ref int pos)
        {
            if (Avx2.IsSupported)
            {
                fixed (byte* p = TokenTerms256)
                {
                    Vector256<byte> termarray = Avx2.LoadVector256(p);
                    for (; pos < bytes.Length; pos++)
                    {
                        var searcharray = Vector256.Create(bytes[pos]);
                        var equals = Avx2.CompareEqual(termarray, searcharray);
                        if (Avx2.MoveMask(equals) != 0)
                        {
                            return;
                        }
                    }
                }
            }
            else
            {
                CommonUtil.ScanTokenEnd(bytes, ref pos);
            }
        }
    }
}
