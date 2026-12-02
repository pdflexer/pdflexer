using BenchmarkDotNet.Attributes;
using System.Collections.Generic;

namespace PdfLexer.Benchmarks.Benchmarks.Experiments
{
    [BenchmarkCategory("Experiments")]
    public class CastingBench
    {
        private readonly List<IPdfObject> _objects = new List<IPdfObject>();

        public CastingBench()
        {
            _objects.Add(new PdfArray());
            _objects.Add(new PdfDictionary());
            _objects.Add(PdfNull.Value);
            _objects.Add(PdfBoolean.True);
            _objects.Add(new PdfStream(null, null));
            _objects.Add(new PdfName("Test"));
            _objects.Add(new PdfIntNumber(1));
            _objects.Add(new PdfString("Test", PdfStringType.Literal, PdfTextEncodingType.PdfDocument));
            _objects.Add(PdfIndirectRef.Create(new PdfName("A")));
        }

        [Benchmark(Baseline = true)]
        public int Pattern()
        {
            int total = 0;
            foreach (var obj in _objects)
            {
                switch (obj)
                {
                    case PdfArray:
                        total += 1;
                        continue;
                    case PdfNull:
                        total += 2;
                        continue;
                    case PdfBoolean:
                        total += 3;
                        continue;
                    case PdfStream:
                        total += 4;
                        continue;
                    case PdfDictionary:
                        total += 5;
                        continue;
                    case PdfName:
                        total += 6;
                        continue;
                    case PdfNumber:
                        total += 7;
                        continue;
                    case PdfString:
                        total += 8;
                        continue;
                    case PdfIndirectRef:
                        total += 9;
                        continue;
                }
            }
            return total;
        }

        [Benchmark]
        public int Enum()
        {
            int total = 0;
            foreach (var obj in _objects)
            {
                switch (obj.Type)
                {
                    case PdfObjectType.ArrayObj:
                        _ = (PdfArray)obj;
                        total += 1;
                        continue;
                    case PdfObjectType.NullObj:
                        _ = (PdfNull)obj;
                        total += 2;
                        continue;
                    case PdfObjectType.BooleanObj:
                        _ = (PdfBoolean)obj;
                        total += 3;
                        continue;
                    case PdfObjectType.StreamObj:
                        _ = (PdfStream)obj;
                        total += 4;
                        continue;
                    case PdfObjectType.DictionaryObj:
                        _ = (PdfDictionary)obj;
                        total += 5;
                        continue;
                    case PdfObjectType.NameObj:
                        _ = (PdfName)obj;
                        total += 6;
                        continue;
                    case PdfObjectType.NumericObj:
                        _ = (PdfNumber)obj;
                        total += 7;
                        continue;
                    case PdfObjectType.StringObj:
                        _ = (PdfString)obj;
                        total += 8;
                        continue;
                    case PdfObjectType.IndirectRefObj:
                        _ = (PdfIndirectRef)obj;
                        total += 9;
                        continue;
                }
            }
            return total;
        }
    }
}
