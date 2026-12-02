using System.Text;
using PDFiumCore;
using PdfLexer;

namespace pdflexer.PdfiumRegressionTester;

internal static class PdfRuntimeInitializer
{
    private static readonly object InitLock = new();
    private static bool _textInitialized;
    private static bool _pdfiumInitialized;

    public static void EnsureTextAndEncodingInitialized()
    {
        if (_textInitialized)
        {
            return;
        }

        lock (InitLock)
        {
            if (_textInitialized)
            {
                return;
            }

            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            CMaps.AddKnownPdfCMaps();
            _textInitialized = true;
        }
    }

    public static void EnsurePdfiumInitialized()
    {
        EnsureTextAndEncodingInitialized();
        if (_pdfiumInitialized)
        {
            return;
        }

        lock (InitLock)
        {
            if (_pdfiumInitialized)
            {
                return;
            }

            fpdfview.FPDF_InitLibrary();
            _pdfiumInitialized = true;
        }
    }
}
