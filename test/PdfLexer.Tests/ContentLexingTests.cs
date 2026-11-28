using PdfLexer.Content;
using PdfLexer.Filters;
using PdfLexer.Lexing;
using PdfLexer.Operators;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace PdfLexer.Tests
{
    public class ContentLexingTests
    {
        [InlineData("<+U,m+D#G#De*R\"B-:W(@qfW~>", "Test encoding ascii", true)]
        [InlineData("<+U,m+D#G#De*R\"B-:W(@qfW~>", "Test encoding ascii", false)]
        [InlineData("<+U,m+D #G#De*R\"B-:W (@qfW~>", "Test encoding ascii", true)] // whitespace
        [InlineData("<+U,m+D #G#De*R\"B-:W (@qfW~>", "Test encoding ascii", false)] // whitespace
        [Theory]
        public void It_Decodes(string encoded, string decoded, bool singleByte)
        {
            var data = Encoding.ASCII.GetBytes(encoded);
            var decoder = new Ascii85Filter();
            var ms = new MemoryStream(data);
            var result = decoder.Decode(ms, null);
            var rms = new MemoryStream();
            if (singleByte)
            {
                int b = 0;
                while ((b = result.ReadByte()) != -1)
                {
                    rms.WriteByte((byte)b);
                }
            } else
            {
                result.CopyTo(rms);
            }
            var str = Encoding.UTF8.GetString(rms.ToArray());
            Assert.Equal(decoded, str);
        }

        [Fact]
        public void It_Lexes_Stream()
        {
            var text = @"q
0.06000 0 0 -0.06000 1 594 cm

870 1095 768 176 re
h
W* n
Q
f";
            var data = Encoding.ASCII.GetBytes(text);

            var scanner = new ContentScanner(new ParsingContext(), data);
            Assert.Equal(PdfOperatorType.q, scanner.Peek());
            Assert.Empty(scanner.Operands);
            var op = scanner.GetCurrentOperation();
            Assert.Equal(PdfOperatorType.q, op.Type);
            scanner.SkipCurrent();
            Assert.Equal(PdfOperatorType.cm, scanner.Peek());
            Assert.Equal(6, scanner.Operands.Count);
            op = scanner.GetCurrentOperation();
            Assert.Equal(PdfOperatorType.cm, op.Type);
            var cm = (cm_Op<double>)op;
            Assert.Equal(0.06, cm.a);
            Assert.Equal(0, cm.b);
            Assert.Equal(0, cm.c);
            Assert.Equal(-0.06, cm.d);
            Assert.Equal(1, cm.e);
            Assert.Equal(594, cm.f);
            scanner.SkipCurrent();
            Assert.Equal(PdfOperatorType.re, scanner.Peek());
            Assert.Equal(4, scanner.Operands.Count);
            op = scanner.GetCurrentOperation();
            Assert.Equal(PdfOperatorType.re, op.Type);
            var re = (re_Op<double>)op;
            Assert.Equal(870, re.x);
            Assert.Equal(1095, re.y);
            Assert.Equal(768, re.width);
            Assert.Equal(176, re.height);
            scanner.SkipCurrent();
            Assert.Equal(PdfOperatorType.h, scanner.Peek());
            Assert.Empty(scanner.Operands);
            scanner.SkipCurrent();
            Assert.Equal(PdfOperatorType.W_Star, scanner.Peek());
            Assert.Empty(scanner.Operands);
            scanner.SkipCurrent();
            Assert.Equal(PdfOperatorType.n, scanner.Peek());
            Assert.Empty(scanner.Operands);
            scanner.SkipCurrent();
            Assert.Equal(PdfOperatorType.Q, scanner.Peek());
            Assert.Empty(scanner.Operands);
            scanner.SkipCurrent();
            Assert.Equal(PdfOperatorType.f, scanner.Peek());
            Assert.Empty(scanner.Operands);
            scanner.SkipCurrent();
        }

        [Fact]
        public void It_Reads_And_Writes_Stream()
        {
            var text = "q\n0.06 0 0 -0.06 1 594 cm\n870 1095 768 176 re\nh\nW*\nn\nQ\nf\n";
            var data = Encoding.ASCII.GetBytes(text);

            var scanner = new ContentScanner(new ParsingContext(), data);
            var ops = new List<IPdfOperation>();
            PdfOperatorType nxt = PdfOperatorType.Unknown;
            while ((nxt = scanner.Peek()) != PdfOperatorType.EOC)
            {
                ops.Add(scanner.GetCurrentOperation());
                scanner.SkipCurrent();
            }

            Assert.Equal(8, ops.Count);

            var str = new MemoryStream();
            foreach (var op in ops)
            {
                op.Serialize(str);
                str.WriteByte((byte)'\n');
            }
            var contents = Encoding.ASCII.GetString(str.ToArray());
            Assert.Equal(text, contents);
        }

        [InlineData(true)]
        [InlineData(false)]
        [Theory]
        public void It_Handles_Inline(bool crlf)
        {
            var txt = @"100 0 0 100 0 0 cm
BI /W 4 /H 4 /CS /RGB /BPC 8
ID
00000z0z00zzz00z0zzz0zzzEI aazazaazzzaazazzzazzz
EI
100 0 0 100 0 0 cm";
            if (crlf)
            {
                txt = txt.Replace("\r\n", "\n");
                txt = txt.Replace("\n", "\r\n");
            } else
            {
                txt = txt.Replace("\r\n", "\n");
            }
            var data = Encoding.ASCII.GetBytes(txt);

            // read then skip
            var scanner = new ContentScanner(new ParsingContext(), data);
            var cm = scanner.Peek();
            Assert.Equal(PdfOperatorType.cm, cm);
            scanner.SkipCurrent();
            var bi = scanner.Peek();
            Assert.Equal(PdfOperatorType.BI, bi);
            var img = scanner.GetCurrentOperation();
            scanner.SkipCurrent();
            cm = scanner.Peek();
            Assert.Equal(PdfOperatorType.cm, cm);

            // just skip
            scanner = new ContentScanner(new ParsingContext(), data);
            cm = scanner.Peek();
            Assert.Equal(PdfOperatorType.cm, cm);
            scanner.SkipCurrent();
            bi = scanner.Peek();
            Assert.Equal(PdfOperatorType.BI, bi);
            scanner.SkipCurrent();
            cm = scanner.Peek();
            Assert.Equal(PdfOperatorType.cm, cm);

            // just data
            scanner = new ContentScanner(new ParsingContext(), data);
            cm = scanner.Peek();
            Assert.Equal(PdfOperatorType.cm, cm);
            scanner.SkipCurrent();
            bi = scanner.Peek();
            Assert.Equal(PdfOperatorType.BI, bi);
            var imgData = scanner.GetCurrentData();
            Assert.Equal(crlf ? 86 : 83, imgData.Length);
            bi = scanner.Peek();
            Assert.Equal(PdfOperatorType.BI, bi);
            scanner.SkipCurrent();
            cm = scanner.Peek();
            Assert.Equal(PdfOperatorType.cm, cm);
        }

        [Fact]
        public void It_Handles_Inline_At_End()
        {
            var txt = @"100 0 0 100 0 0 cm
BI /W 4 /H 4 /CS /RGB /BPC 8
ID
00000z0z00zzz00z0zzz0zzzEI aazazaazzzaazazzzazzz
EI";
            txt = txt.Replace("\r\n", "\n");
            var data = Encoding.ASCII.GetBytes(txt);

            // read then skip
            var scanner = new ContentScanner(new ParsingContext(), data);
            var cm = scanner.Peek();
            Assert.Equal(PdfOperatorType.cm, cm);
            scanner.SkipCurrent();
            Assert.Equal(PdfOperatorType.BI, scanner.Peek());
            var imgData = scanner.GetCurrentData();
            Assert.Equal(83, imgData.Length);
            scanner.SkipCurrent();
            Assert.Equal(PdfOperatorType.EOC, scanner.Peek());

            // read data
            scanner = new ContentScanner(new ParsingContext(), data);
            cm = scanner.Peek();
            Assert.Equal(PdfOperatorType.cm, cm);
            scanner.SkipCurrent();
            Assert.Equal(PdfOperatorType.BI, scanner.Peek());
            var op = scanner.GetCurrentOperation();
            var opImage = op as InlineImage_Op<double>;
            Assert.Equal(48, opImage?.allData?.Length ?? 0);
            scanner.SkipCurrent();
            Assert.Equal(PdfOperatorType.EOC, scanner.Peek());
        }

        [Fact]
        public void It_Handles_DP()
        {
            var txt = @"/DocumentSetup << /PageOrigin [ 11
12
]
/RulerOrigin [ 0
0
]
>>
DP
q
Q";
            txt = txt.Replace("\r\n", "\n");
            var data = Encoding.ASCII.GetBytes(txt);

            // read then skip
            var scanner = new ContentScanner(new ParsingContext(), data);
            var dp = scanner.Peek();
            Assert.Equal(PdfOperatorType.DP, dp);
            var op = (DP_Op<double>)scanner.GetCurrentOperation();
            Assert.Equal("DocumentSetup", op.tag);
            Assert.Equal(PdfObjectType.DictionaryObj, op.props.Type);
            var dict = (PdfDictionary)op.props;
            Assert.Equal(2, dict.Count);
            scanner.SkipCurrent();
            var q = scanner.Peek();
            Assert.Equal(PdfOperatorType.q, q);
        }

        [Fact]
        public void It_Handles_BDC_Inline()
        {
            var txt = @"/Layer << /Printed true
/Visible true
/Preview true
/Dimmed false
/Title (Calque 1)
/Transparency false
/flatLayer false
/Editable true
/Color [ 20224
32768
65535
]
>>
BDC
q";
            txt = txt.Replace("\r\n", "\n");
            var data = Encoding.ASCII.GetBytes(txt);

            // read then skip
            var scanner = new ContentScanner(new ParsingContext(), data);
            var bdc = scanner.Peek();
            Assert.Equal(PdfOperatorType.BDC, bdc);
            var op = scanner.GetCurrentOperation();
            scanner.SkipCurrent();
            var q = scanner.Peek();
            Assert.Equal(PdfOperatorType.q, q);
        }

        [Fact]
        public void It_Fixes_Bad_Name()
        {
            var txt = @"0.1 /F1 Do";
            var data = Encoding.ASCII.GetBytes(txt);

            // read then skip
            var scanner = new ContentScanner(new ParsingContext(), data);
            var doOp = scanner.Peek();
            Assert.Equal(PdfOperatorType.Do, doOp);
            var succeeded = scanner.TryGetCurrentOperation(out var doOpObj);
            Assert.True(succeeded);
            Assert.Equal(PdfOperatorType.Do, doOpObj.Type);
            var obj = (Do_Op<double>)doOpObj;
            Assert.Equal("F1", obj.name);
        }

        [Fact]
        public void It_Fixes_Bad_Numbers()
        {
            var txt = @"100 0 0 100 /Bad 0 0 cm";
            var data = Encoding.ASCII.GetBytes(txt);

            // read then skip
            var scanner = new ContentScanner(new ParsingContext(), data);
            var op = scanner.Peek();
            Assert.Equal(PdfOperatorType.cm, op);
            var succeeded = scanner.TryGetCurrentOperation(out var opObj);
            Assert.True(succeeded);
            Assert.Equal(PdfOperatorType.cm, opObj.Type);
            var obj = (cm_Op<double>)opObj;
            Assert.Equal(100, obj.a);
            Assert.Equal(0, obj.b);
            Assert.Equal(0, obj.c);
            Assert.Equal(100, obj.d);
            Assert.Equal(0, obj.e);
            Assert.Equal(0, obj.f);
        }

        [Fact]
        public void It_Handles_Inline_Jpeg_With_False_EI_And_Unclosed_Paren()
        {
            // Reproduces false-positive EI inside DCTDecode scan data:
            //   \t E I \f \x12 O <sp> H \x90 \xB3 ( ... FF D9
            // Also embeds a fake FF D9 inside an APP1 segment to verify marker-length skipping.
            var ms = new MemoryStream();
            void WriteAscii(string s) => ms.Write(Encoding.ASCII.GetBytes(s));

            WriteAscii("q 100 0 0 100 0 0 cm BI /W 4 /H 4 /BPC 8 /CS /RGB /F /DCT/D [0 1 0 1 0 1]ID ");
            var jpegStart = (int)ms.Position;
            // SOI
            ms.Write(new byte[] { 0xFF, 0xD8 });
            // APP1 segment (length = 10 including 2-byte length) containing fake EOI + EI
            ms.Write(new byte[] { 0xFF, 0xE1, 0x00, 0x0A, 0xFF, 0xD9, 0x20, (byte)'E', (byte)'I', 0x20, (byte)'Q', 0x20 });
            // SOS marker (length = 6 including 2-byte length)
            ms.Write(new byte[] { 0xFF, 0xDA, 0x00, 0x06, 0x01, 0x01, 0x00, 0x00 });
            // Entropy-coded scan data with byte-stuffed FF 00, false "\tEI\f\x12O H\x90\xB3", and unclosed '('
            ms.Write(new byte[] {
                0x11, 0xFF, 0x00, 0xD9, 0x40,
                0x09, (byte)'E', (byte)'I', 0x0C, 0x12, (byte)'O', 0x20, (byte)'H', 0x90, 0xB3,
                0x28, 0xC6, 0xA4, 0xFF, 0x00, 0x59
            });
            // Real EOI
            ms.Write(new byte[] { 0xFF, 0xD9 });
            var jpegEnd = (int)ms.Position;
            WriteAscii(" EI Q BT /F653 12 Tf (Hello) Tj ET");

            var data = ms.ToArray();

            // Verify ContentStreamScanner
            var ctx = new ParsingContext();
            var css = new ContentStreamScanner(ctx, data);
            var cssOps = new List<PdfOperatorType>();
            var cssFonts = new List<string>();
            byte[] extractedJpeg = null;
            while (css.Advance())
            {
                cssOps.Add(css.CurrentOperator);
                if (css.CurrentOperator == PdfOperatorType.EI && css.TryGetCurrentOperation<double>(out var imgOp))
                {
                    extractedJpeg = ((InlineImage_Op<double>)imgOp).allData;
                }
                else if (css.CurrentOperator == PdfOperatorType.Tf && css.TryGetCurrentOperation<double>(out var tfOp))
                {
                    cssFonts.Add(((Tf_Op<double>)tfOp).font.Value);
                }
            }

            Assert.Equal(0, ctx.ErrorCount);
            Assert.Contains(PdfOperatorType.EI, cssOps);
            Assert.Contains(PdfOperatorType.ET, cssOps);
            Assert.Equal(new[] { "F653" }, cssFonts);
            Assert.NotNull(extractedJpeg);
            Assert.True(extractedJpeg!.Length >= jpegEnd - jpegStart);
            Assert.Equal(0xFF, extractedJpeg[0]);
            Assert.Equal(0xD8, extractedJpeg[1]);

            // Verify ContentScanner
            var csCtx = new ParsingContext();
            var cs = new ContentScanner(csCtx, data);
            var csOps = new List<PdfOperatorType>();
            var csFonts = new List<string>();
            PdfOperatorType cur;
            while ((cur = cs.Peek()) != PdfOperatorType.EOC)
            {
                csOps.Add(cur);
                if (cur == PdfOperatorType.Tf && cs.GetCurrentOperation() is Tf_Op<double> tf)
                {
                    csFonts.Add(tf.font.Value);
                }
                cs.SkipCurrent();
            }

            Assert.Equal(0, csCtx.ErrorCount);
            Assert.Contains(PdfOperatorType.BI, csOps);
            Assert.Contains(PdfOperatorType.ET, csOps);
            Assert.Equal(new[] { "F653" }, csFonts);
        }

        [Fact]
        public void It_Handles_Inline_Flate_With_False_EI_Patterns()
        {
            // No JPEG/length hint: relies on content-stream lookahead heuristic to reject false EIs.
            var ms = new MemoryStream();
            void WriteAscii(string s) => ms.Write(Encoding.ASCII.GetBytes(s));

            WriteAscii("q BI /W 8 /H 8 /BPC 8 /CS /G /F /Fl ID ");
            ms.Write(new byte[] {
                0x78, 0x9C,
                // False EI followed by control byte 0x12 and invalid operator 'O'
                0x09, (byte)'E', (byte)'I', 0x0C, 0x12, (byte)'O', 0x20, (byte)'H', 0x90, 0xB3,
                // False EI followed by a single valid op 'Q' then binary 0x90
                0x20, (byte)'E', (byte)'I', 0x20, (byte)'Q', 0x90, 0xA1, 0x28, 0x10
            });
            WriteAscii(" EI Q BT /F1 10 Tf (ok) Tj ET");

            var data = ms.ToArray();

            var ctx = new ParsingContext();
            var css = new ContentStreamScanner(ctx, data);
            var fonts = new List<string>();
            while (css.Advance())
            {
                if (css.CurrentOperator == PdfOperatorType.Tf && css.TryGetCurrentOperation<double>(out var op))
                {
                    fonts.Add(((Tf_Op<double>)op).font.Value);
                }
            }
            Assert.Equal(0, ctx.ErrorCount);
            Assert.Equal(new[] { "F1" }, fonts);

            var csCtx = new ParsingContext();
            var cs = new ContentScanner(csCtx, data);
            var csFonts = new List<string>();
            PdfOperatorType cur;
            while ((cur = cs.Peek()) != PdfOperatorType.EOC)
            {
                if (cur == PdfOperatorType.Tf && cs.GetCurrentOperation() is Tf_Op<double> tf)
                {
                    csFonts.Add(tf.font.Value);
                }
                cs.SkipCurrent();
            }
            Assert.Equal(0, csCtx.ErrorCount);
            Assert.Equal(new[] { "F1" }, csFonts);
        }

        [Fact]
        public void It_Handles_Inline_Followed_By_Delimiter_And_BackToBack_Inline()
        {
            var txt = "BI /W 2 /H 1 /CS /G /BPC 8\nID\nAB\nEI/F1 12 Tf BI /W 2 /H 1 /CS /G /BPC 8\nID\nCD\nEI Q";
            var data = Encoding.ASCII.GetBytes(txt);

            var ctx = new ParsingContext();
            var css = new ContentStreamScanner(ctx, data);
            var ops = new List<PdfOperatorType>();
            while (css.Advance())
            {
                ops.Add(css.CurrentOperator);
            }

            Assert.Equal(0, ctx.ErrorCount);
            Assert.Equal(new[] { PdfOperatorType.EI, PdfOperatorType.Tf, PdfOperatorType.EI, PdfOperatorType.Q }, ops);

            var csCtx = new ParsingContext();
            var cs = new ContentScanner(csCtx, data);
            var csOps = new List<PdfOperatorType>();
            PdfOperatorType cur;
            while ((cur = cs.Peek()) != PdfOperatorType.EOC)
            {
                csOps.Add(cur);
                cs.SkipCurrent();
            }
            Assert.Equal(0, csCtx.ErrorCount);
            Assert.Equal(new[] { PdfOperatorType.BI, PdfOperatorType.Tf, PdfOperatorType.BI, PdfOperatorType.Q }, csOps);
        }

        [Fact]
        public void It_Handles_Truncated_Inline_Before_Second_Inline_And_BX_And_Utf8_Name()
        {
            // Image 1 claims 4x4 RGB (48 bytes) but is truncated to 4 bytes, followed by BX <custom> EX,
            // a UTF-8 name (/Calque_é), and Image 2. Ensures image 1 does not overshoot into image 2.
            var ms = new MemoryStream();
            void WriteBytes(string s) => ms.Write(Encoding.UTF8.GetBytes(s));

            WriteBytes("BI /W 4 /H 4 /CS /RGB /BPC 8\nID\nABCD\nEI \0Q \0BX /CustomOp 1 ZZ EX /Calque_é BMC /F9 12 Tf EMC BI /W 1 /H 1 /CS /G /BPC 8\nID\nX\nEI Q");
            var data = ms.ToArray();

            var ctx = new ParsingContext();
            var css = new ContentStreamScanner(ctx, data);
            var ops = new List<PdfOperatorType>();
            var fonts = new List<string>();
            while (css.Advance())
            {
                ops.Add(css.CurrentOperator);
                if (css.CurrentOperator == PdfOperatorType.Tf && css.TryGetCurrentOperation<double>(out var tfOp))
                {
                    fonts.Add(((Tf_Op<double>)tfOp).font.Value);
                }
            }

            Assert.Equal(0, ctx.ErrorCount);
            Assert.Equal(2, ops.Count(x => x == PdfOperatorType.EI));
            Assert.Contains(PdfOperatorType.BX, ops);
            Assert.Contains(PdfOperatorType.EX, ops);
            Assert.Contains(PdfOperatorType.BMC, ops);
            Assert.Equal(new[] { "F9" }, fonts);
        }

        [Fact]
        public void It_Falls_Back_To_Last_EI_When_Trailing_Content_Is_Corrupt()
        {
            // Both a false EI inside image data and the real EI are followed by invalid/binary bytes,
            // so strict and relaxed lookahead fail; fallback must choose the last EI, not the earlier false one.
            var ms = new MemoryStream();
            void WriteAscii(string s) => ms.Write(Encoding.ASCII.GetBytes(s));

            WriteAscii("BI /W 2 /H 2 /CS /G /BPC 8\nID\n");
            var imageStart = (int)ms.Position;
            ms.Write(new byte[] { 0x01, 0x20, (byte)'E', (byte)'I', 0x20, 0x90, 0xA1, 0xB2, 0xC3 });
            var realEiOffset = (int)ms.Position;
            ms.Write(new byte[] { (byte)'E', (byte)'I', 0x20, 0x80, 0x81, 0x82 });

            var data = ms.ToArray();

            var ctx = new ParsingContext();
            int found = InlineImageHelper.FindEndOfImage(ctx, data, imageStart - 1);
            Assert.Equal(realEiOffset, found);
            Assert.Equal(1, ctx.ErrorCount);
        }

        [Fact]
        public void It_Rejects_Single_Line_False_EI_Percent_And_Preserves_CR_NonLF_Tail()
        {
            // Single-line stream with no CR/LF after a false "EI%" inside ASCII85 payload.
            var a85 = Encoding.ASCII.GetBytes("q BI /W 2 /H 1 /BPC 8 /CS /G /F /A85 ID 9jqo^ EI%abc~> EI Q BT /F1 12 Tf (ok) Tj ET");
            var ctx = new ParsingContext();
            var css = new ContentStreamScanner(ctx, a85);
            var fonts = new List<string>();
            while (css.Advance())
            {
                if (css.CurrentOperator == PdfOperatorType.Tf && css.TryGetCurrentOperation<double>(out var op))
                {
                    fonts.Add(((Tf_Op<double>)op).font.Value);
                }
            }
            Assert.Equal(0, ctx.ErrorCount);
            Assert.Equal(new[] { "F1" }, fonts);

            // Payload ending in '\r' followed by non-'\n' byte 'X' directly before EI must not drop 'X'.
            var crTail = Encoding.ASCII.GetBytes("BI /W 2 /H 1 /BPC 8 /CS /G ID \rXEI Q");
            var css2 = new ContentStreamScanner(new ParsingContext(), crTail);
            byte[] cssData = null;
            while (css2.Advance())
            {
                if (css2.CurrentOperator == PdfOperatorType.EI && css2.TryGetCurrentOperation<double>(out var op))
                {
                    cssData = ((InlineImage_Op<double>)op).allData;
                }
            }
            Assert.Equal(new byte[] { (byte)'\r', (byte)'X' }, cssData);

            var cs2 = new ContentScanner(new ParsingContext(), crTail);
            byte[] csData = null;
            PdfOperatorType cur;
            while ((cur = cs2.Peek()) != PdfOperatorType.EOC)
            {
                if (cur == PdfOperatorType.BI && cs2.GetCurrentOperation() is InlineImage_Op<double> img)
                {
                    csData = img.allData;
                }
                cs2.SkipCurrent();
            }
            Assert.Equal(new byte[] { (byte)'\r', (byte)'X' }, csData);
        }
    }
}
