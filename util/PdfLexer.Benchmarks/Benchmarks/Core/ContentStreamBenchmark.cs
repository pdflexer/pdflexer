using BenchmarkDotNet.Attributes;
using PdfLexer.Lexing;
using PdfLexer.Operators;
using System.Collections.Generic;
using System.Text;

namespace PdfLexer.Benchmarks.Benchmarks.Core
{
    [BenchmarkCategory("Internal", "Core")]
    public class ContentStreamBenchmark
    {
        internal const string SampleContent = @"q
0.24 0 0 0.24 0 0 cm
/R7 gs
0 G
0 g
q
4.16667 0 0 4.16667 0 0 cm
BT
/R8 12 Tf
1.00078 0 0 1 297.441 56.9203 Tm
[(\001) 0.390321(\002)] TJ
/R10 10.08 Tf
1.00074 0 0 1 309.441 56.9203 Tm
(\001) Tj
/R8 12 Tf
1.00078 0 0 1 314.481 56.9203 Tm
[(\002) 0.390321(\001)] TJ
ET
Q
q
1360.34 280.168 m
1362.34 280.168 l
1362.34 230.168 l
1360.34 230.168 l
h
W
n
q
4.16667 0 0 4.16667 0 0 cm
BT
/R8 12 Tf
1.00078 0 0 1 326.481 56.9203 Tm
(\002) Tj
ET
Q
Q
q
4.16667 0 0 4.16667 0 0 cm
BT
/R8 12 Tf
1.00078 0 0 1 90.0806 731.32 Tm
[(\003) -19.205(\004) 0.779304(\005) -19.205(\006) -19.2051(\007) -19.205(\b) -19.205(\t) -19.205(\n) 0.779421(\013) -19.205(\f) -19.205(\r) -19.205(\016) -19.205(\016) -19.2051(\017) 0.778202(\002) -519.204(\020) -19.2062(\021) -19.2062(\022) -19.2062(\023) 0.778202(\024) -19.2062(\025) -19.2062(\026) 0.778202(\027) -19.2062(\030) -19.2062(\031) -19.2062(\032) -19.2062(\033) 1000] TJ
ET
Q
353.336 3128.17 2 2 re
f
355.336 3128.17 1416 2 re
f
1771.34 2875.17 2 253 re
f
q
4.16667 0 0 4.16667 0 0 cm
BT
/R8 12 Tf
1.00078 0 0 1 85.0406 670.12 Tm
(\002) Tj
30.24 TL
T*
[(\002) -519.205(\002) -499.221(\002) -519.205(\002) -519.206(\002) -519.206(\002) -519.206(\002) -519.206(\002) -499.221(\002) -519.206(\002) -519.206(\002) -519.204(\002) -519.206(%) -19.205(\002) -499.22(\002) -519.204(\002) -519.204(\002) -519.204(\002) -519.205(&)] TJ
/R12 10.56 Tf
1.0008 0 0 1 316.641 639.88 Tm
(\001) Tj
/R8 12 Tf
1.00078 0 0 1 85.0406 609.64 Tm
[(\002) -519.205(\002) -499.221(\002) -519.205(\002) -519.206(\002) -519.206(\002) -519.206(\002) -519.205(') 0.779421(#) -19.205($) -19.205(\() -19.205(\)) -19.205(*) -19.205(+) 0.778202(,) -19.2051(-) -19.2062(.) -19.2051(/) -19.2062(0) 0.778202(1) -19.2051(2) -19.2062(3) 0.779304(4) -19.2062(5) -19.2062(6) -19.2051(0) -19.2062(1) -19.2051(7)] TJ
/R12 10.56 Tf
1.0008 0 0 1 426.321 609.64 Tm
(\001) Tj
/R8 12 Tf
1.00078 0 0 1 85.0406 579.4 Tm
[(\002) -519.205(\002) -499.221(\002) -519.205(\002) -519.206(\002) -519.206(\002) -519.206(\002) -519.205(8) 0.779421(9) -19.2051(:) -19.205(2) -19.205(3) -19.2051(.) -19.205(;) 0.778202(<) -19.2051(=) -19.2062(>) -19.2062(\033) -19.2051(4) 0.778202(?) -19.2062(@) -19.2062(A) 0.778202(B) -19.2062(\027) -19.2062(C) -19.2062(#) -19.2062(D) -19.2051(.) 0.778202(E) -19.2062(F) -19.2062(G) -19.2062(0) -19.2062(7)] TJ
ET
Q
Q";

        private readonly List<byte[]> _samples = new List<byte[]>();
        private readonly ParsingContext _ctx = new ParsingContext();

        [GlobalSetup]
        public void Setup()
        {
            _samples.Clear();
            _samples.Add(Encoding.ASCII.GetBytes(SampleContent));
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
    }
}
