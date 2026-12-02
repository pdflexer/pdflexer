namespace pdflexer.PdfiumRegressionTester;

internal static class CorpusDownloader
{
    public static async Task<int> DownloadAsync(string pdfsDir, int timeoutSec = 60, int maxConcurrency = 4)
    {
        if (string.IsNullOrWhiteSpace(pdfsDir) || !Directory.Exists(pdfsDir))
        {
            Console.Error.WriteLine($"PDFs directory does not exist: {pdfsDir}");
            return 1;
        }

        var links = Directory.GetFiles(pdfsDir, "*.link", SearchOption.TopDirectoryOnly)
            .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (links.Length == 0)
        {
            Console.WriteLine($"No .link files found in {pdfsDir}.");
            return 0;
        }

        Console.WriteLine($"Found {links.Length} .link file(s) in {pdfsDir}. Timeout={timeoutSec}s, Concurrency={maxConcurrency}.");

        using var handler = new HttpClientHandler { AllowAutoRedirect = true };
        using var client = new HttpClient(handler)
        {
            Timeout = timeoutSec > 0 ? TimeSpan.FromSeconds(timeoutSec) : Timeout.InfiniteTimeSpan
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PdfLexer-RegressionTester/1.0");

        using var gate = new SemaphoreSlim(Math.Max(1, maxConcurrency));
        var completed = 0;
        var downloaded = 0;
        var skipped = 0;
        var failed = 0;

        var tasks = links.Select(async link =>
        {
            await gate.WaitAsync();
            try
            {
                var targetPdf = Path.Combine(pdfsDir, "__" + Path.GetFileNameWithoutExtension(link));
                if (File.Exists(targetPdf))
                {
                    Interlocked.Increment(ref skipped);
                    var c = Interlocked.Increment(ref completed);
                    if (c % 25 == 0 || c == links.Length)
                    {
                        Console.WriteLine($"[{c}/{links.Length}] downloaded={downloaded}, skipped={skipped}, failed={failed}");
                    }
                    return;
                }

                var url = RewriteArchiveUrl(File.ReadAllText(link).Trim());
                var tempPath = targetPdf + ".part";
                try
                {
                    using var stream = await client.GetStreamAsync(url);
                    using (var fs = File.Create(tempPath))
                    {
                        await stream.CopyToAsync(fs);
                    }
                    File.Move(tempPath, targetPdf, overwrite: true);
                    Interlocked.Increment(ref downloaded);
                }
                catch (Exception ex)
                {
                    Tests.TestRunner.TryDeleteFile(tempPath);
                    Interlocked.Increment(ref failed);
                    Console.WriteLine($"[DLFailed] {Path.GetFileName(link)} ({url}): {ex.Message}");
                }

                var done = Interlocked.Increment(ref completed);
                if (done % 10 == 0 || done == links.Length)
                {
                    Console.WriteLine($"[{done}/{links.Length}] downloaded={downloaded}, skipped={skipped}, failed={failed}");
                }
            }
            finally
            {
                gate.Release();
            }
        });

        await Task.WhenAll(tasks);
        Console.WriteLine($"Download complete: total={links.Length}, downloaded={downloaded}, skipped={skipped}, failed={failed}.");
        return 0;
    }

    internal static string RewriteArchiveUrl(string url)
    {
        if (url.StartsWith("https://web.archive.org/", StringComparison.OrdinalIgnoreCase))
        {
            var segs = url.Split("/http://");
            if (segs.Length == 2)
            {
                return segs[0] + "id_/http://" + segs[1];
            }

            segs = url.Split("/https://");
            if (segs.Length == 2)
            {
                return segs[0] + "id_/https://" + segs[1];
            }
        }
        return url;
    }
}
