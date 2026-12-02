using BenchmarkDotNet.Attributes;
using PdfLexer.Filters;
using System;
using System.IO;
using System.Text;

namespace PdfLexer.Benchmarks.Benchmarks.Core
{
    [BenchmarkCategory("Internal", "Core")]
    public class FilterBenchmark
    {
        private const int PayloadBytes = 64 * 1024;
        private readonly byte[] _scratch = new byte[8192];

        private byte[] _rawBytes;
        private byte[] _flateCompressed;
        private byte[] _pngPredictorCompressed;
        private PdfDictionary _pngPredictorParms;
        private byte[] _lzwCompressed;
        private byte[] _ccittCompressed;
        private PdfDictionary _ccittParms;
        private byte[] _ascii85Encoded;
        private byte[] _asciiHexEncoded;
        private byte[] _runLengthEncoded;

        [GlobalSetup]
        public void Setup()
        {
            BenchmarkCorpus.EnsureInitialized();

            _rawBytes = new byte[PayloadBytes];
            for (int i = 0; i < _rawBytes.Length; i++)
            {
                _rawBytes[i] = (byte)(((i * 7) + (i >> 6)) & 0xFF);
            }

            // Flate encoded payload
            using (var zlib = new ZLibLexerStream())
            {
                zlib.Write(_rawBytes);
                using var ms = new MemoryStream();
                zlib.Complete().CopyEncodedData(ms);
                _flateCompressed = ms.ToArray();
            }

            // Flate + PNG Up predictor (Predictor=12, Columns=256, Colors=3, BitsPerComponent=8 -> stride 768 + 1 filter byte)
            const int columns = 256;
            const int colors = 3;
            const int stride = columns * colors;
            const int rows = 85;
            var pngPayload = new byte[rows * (stride + 1)];
            for (int r = 0; r < rows; r++)
            {
                int rowOff = r * (stride + 1);
                pngPayload[rowOff] = 2; // PNG Up
                for (int c = 0; c < stride; c++)
                {
                    pngPayload[rowOff + 1 + c] = (byte)((c + r) & 0x3F);
                }
            }
            using (var zlibPng = new ZLibLexerStream())
            {
                zlibPng.Write(pngPayload);
                using var ms = new MemoryStream();
                zlibPng.Complete().CopyEncodedData(ms);
                _pngPredictorCompressed = ms.ToArray();
            }
            _pngPredictorParms = new PdfDictionary
            {
                [PdfName.Predictor] = new PdfIntNumber(12),
                [PdfName.Columns] = new PdfIntNumber(columns),
                [PdfName.Colors] = new PdfIntNumber(colors),
                [PdfName.BitsPerComponent] = new PdfIntNumber(8)
            };

            // LZW encoded payload (PDF MSB-first with Clear=256, EOD=257)
            _lzwCompressed = EncodeLzw(_rawBytes);

            // Real CCITT stream extracted from tracked corpus PDF
            ExtractCcittFixture();

            // Ascii85 encoded payload (~> terminator)
            _ascii85Encoded = EncodeAscii85(_rawBytes);

            // AsciiHex encoded payload (> terminator)
            _asciiHexEncoded = Encoding.ASCII.GetBytes(Convert.ToHexString(_rawBytes) + ">");

            // RunLength encoded payload (repeated runs ending with EOD=128)
            _runLengthEncoded = EncodeRunLength(_rawBytes);

            if (FlateDecode() <= 0 ||
                FlateDecodePngPredictor() <= 0 ||
                FlateEncode() <= 0 ||
                LzwDecode() <= 0 ||
                CcittDecode() <= 0 ||
                Ascii85Decode() <= 0 ||
                AsciiHexDecode() <= 0 ||
                RunLengthDecode() <= 0)
            {
                throw new InvalidOperationException("FilterBenchmark produced zero output during verification.");
            }
        }

        private void ExtractCcittFixture()
        {
            var pdfPath = BenchmarkCorpus.GetPdfPath("ccitt_EndOfBlock_false.pdf");
            using var doc = PdfDocument.Open(File.ReadAllBytes(pdfPath));
            foreach (var page in doc.Pages)
            {
                var xobjs = page.Resources?.Get<PdfDictionary>(PdfName.XObject);
                if (xobjs == null)
                {
                    continue;
                }
                foreach (var kv in xobjs)
                {
                    if (kv.Value.Resolve() is PdfStream stream &&
                        stream.Dictionary.Get<PdfName>(PdfName.Subtype) == PdfName.Image)
                    {
                        using var raw = stream.Contents.GetEncodedData();
                        using var ms = new MemoryStream();
                        raw.CopyTo(ms);
                        _ccittCompressed = ms.ToArray();
                        _ccittParms = stream.Dictionary.Get<PdfDictionary>(PdfName.DecodeParms) ?? new PdfDictionary();
                        return;
                    }
                }
            }
            throw new InvalidOperationException("Failed to locate CCITT image stream in ccitt_EndOfBlock_false.pdf.");
        }

        private static byte[] EncodeLzw(byte[] input)
        {
            // Minimal valid PDF LZW encoder (9..12 bits, EarlyChange=1, resets via Clear=256 when table fills).
            using var ms = new MemoryStream();
            int bitBuf = 0;
            int bitCount = 0;

            void WriteBits(int code, int bits)
            {
                bitBuf = (bitBuf << bits) | code;
                bitCount += bits;
                while (bitCount >= 8)
                {
                    bitCount -= 8;
                    ms.WriteByte((byte)((bitBuf >> bitCount) & 0xFF));
                }
            }

            var table = new System.Collections.Generic.Dictionary<(int prefix, byte b), int>(4096);
            int codeLen = 9;
            int nextCode = 258;

            WriteBits(256, codeLen);
            int prefix = -1;
            for (int i = 0; i < input.Length; i++)
            {
                byte c = input[i];
                if (prefix == -1)
                {
                    prefix = c;
                    continue;
                }

                if (table.TryGetValue((prefix, c), out int next))
                {
                    prefix = next;
                }
                else
                {
                    WriteBits(prefix, codeLen);
                    if (nextCode < 4095)
                    {
                        table[(prefix, c)] = nextCode++;
                        if (nextCode + 1 == 512) codeLen = 10;
                        else if (nextCode + 1 == 1024) codeLen = 11;
                        else if (nextCode + 1 == 2048) codeLen = 12;
                    }
                    else
                    {
                        WriteBits(256, codeLen);
                        table.Clear();
                        codeLen = 9;
                        nextCode = 258;
                    }
                    prefix = c;
                }
            }

            if (prefix != -1)
            {
                WriteBits(prefix, codeLen);
            }
            WriteBits(257, codeLen);
            if (bitCount > 0)
            {
                ms.WriteByte((byte)((bitBuf << (8 - bitCount)) & 0xFF));
            }
            return ms.ToArray();
        }

        private static byte[] EncodeAscii85(byte[] data)
        {
            using var ms = new MemoryStream(data.Length * 5 / 4 + 16);
            Span<byte> group = stackalloc byte[5];
            int i = 0;
            for (; i + 4 <= data.Length; i += 4)
            {
                uint val = ((uint)data[i] << 24) | ((uint)data[i + 1] << 16) | ((uint)data[i + 2] << 8) | data[i + 3];
                if (val == 0)
                {
                    ms.WriteByte((byte)'z');
                }
                else
                {
                    for (int k = 4; k >= 0; k--)
                    {
                        group[k] = (byte)((val % 85) + 33);
                        val /= 85;
                    }
                    ms.Write(group);
                }
            }
            int rem = data.Length - i;
            if (rem > 0)
            {
                uint val = 0;
                for (int k = 0; k < 4; k++)
                {
                    val = (val << 8) | (k < rem ? data[i + k] : 0u);
                }
                for (int k = 4; k >= 0; k--)
                {
                    group[k] = (byte)((val % 85) + 33);
                    val /= 85;
                }
                ms.Write(group[..(rem + 1)]);
            }
            ms.WriteByte((byte)'~');
            ms.WriteByte((byte)'>');
            return ms.ToArray();
        }

        private static byte[] EncodeRunLength(byte[] data)
        {
            // Repeat runs (header >= 129, count = 2..128) cleanly exercise RunLengthStream.
            using var ms = new MemoryStream(data.Length / 4);
            int remaining = data.Length;
            int idx = 0;
            while (remaining > 0)
            {
                int run = Math.Min(64, remaining);
                if (run >= 2)
                {
                    ms.WriteByte((byte)(257 - run));
                    ms.WriteByte(data[idx]);
                }
                idx += run;
                remaining -= run;
            }
            ms.WriteByte(128); // EOD
            return ms.ToArray();
        }

        private int Drain(Stream decoded)
        {
            int total = 0;
            int read;
            // Use > 0 rather than != 0 because RunLengthStream returns -1 on EOF.
            while ((read = decoded.Read(_scratch, 0, _scratch.Length)) > 0)
            {
                total += read;
            }
            return total;
        }

        [Benchmark(Baseline = true)]
        public int FlateDecode()
        {
            using var src = new MemoryStream(_flateCompressed, writable: false);
            using var decoded = FlateFilter.Instance.Decode(src, null);
            return Drain(decoded);
        }

        [Benchmark]
        public int FlateDecodePngPredictor()
        {
            using var src = new MemoryStream(_pngPredictorCompressed, writable: false);
            using var decoded = FlateFilter.Instance.Decode(src, _pngPredictorParms);
            return Drain(decoded);
        }

        [Benchmark]
        public int FlateEncode()
        {
            using var zlib = new ZLibLexerStream();
            zlib.Write(_rawBytes);
            return zlib.Complete().Length;
        }

        [Benchmark]
        public int LzwDecode()
        {
            using var src = new MemoryStream(_lzwCompressed, writable: false);
            using var decoded = LZWFilter.Instance.Decode(src, null);
            return Drain(decoded);
        }

        [Benchmark]
        public int CcittDecode()
        {
            using var src = new MemoryStream(_ccittCompressed, writable: false);
            using var decoded = CCITTFilter.Instance.Decode(src, _ccittParms);
            return Drain(decoded);
        }

        [Benchmark]
        public int Ascii85Decode()
        {
            using var src = new MemoryStream(_ascii85Encoded, writable: false);
            using var decoded = Ascii85Filter.Instance.Decode(src, null);
            return Drain(decoded);
        }

        [Benchmark]
        public int AsciiHexDecode()
        {
            using var src = new MemoryStream(_asciiHexEncoded, writable: false);
            using var decoded = AsciiHexFilter.Instance.Decode(src, null);
            return Drain(decoded);
        }

        [Benchmark]
        public int RunLengthDecode()
        {
            using var src = new MemoryStream(_runLengthEncoded, writable: false);
            using var decoded = RunLengthFilter.Instance.Decode(src, null);
            return Drain(decoded);
        }
    }
}
