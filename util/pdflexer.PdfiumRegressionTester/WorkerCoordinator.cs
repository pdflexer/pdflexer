using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace pdflexer.PdfiumRegressionTester;

internal sealed class WorkerManifest
{
    public required string Suite { get; init; }
    public required string DataDir { get; init; }
    public required string OutputDir { get; init; }
    public string? PdfsDir { get; init; }
    public int Ppp { get; init; } = 2;
    public CompareMode CompareMode { get; init; } = CompareMode.Exact;
    public int? MaxPages { get; init; }
    public bool KeepOutputs { get; init; }
    public bool AlwaysDumpOverlays { get; init; }
    public bool Strict { get; init; }
    public required string WorkerId { get; init; }
    public required List<string> PdfPaths { get; init; }
}

internal static class WorkerCoordinator
{
    private const string StartPrefix = "@@START|";
    private const string DonePrefix = "@@DONE|";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public static async Task<List<FileTestOutcome>> RunSuiteWithWorkersAsync(
        SuiteRunConfig config,
        IReadOnlyList<string> pdfPaths,
        Dictionary<string, ErrInfo> baselineMap,
        int? chunkSizeOverride = null)
    {
        if (pdfPaths.Count == 0)
        {
            return new List<FileTestOutcome>();
        }

        var workerCount = Math.Max(1, Math.Min(config.Workers, pdfPaths.Count));
        var chunkSize = chunkSizeOverride.HasValue && chunkSizeOverride.Value > 0
            ? chunkSizeOverride.Value
            : pdfPaths.Count <= workerCount
                ? 1
                : Math.Clamp((int)Math.Ceiling(pdfPaths.Count / (double)(workerCount * 2)), 1, 8);

        // Sort largest files first so long-running PDFs start early
        var sortedBySize = pdfPaths
            .OrderByDescending(p => File.Exists(p) ? new FileInfo(p).Length : 0L)
            .ToList();

        var workQueue = new ConcurrentQueue<List<string>>();
        for (var i = 0; i < sortedBySize.Count; i += chunkSize)
        {
            workQueue.Enqueue(sortedBySize.Skip(i).Take(chunkSize).ToList());
        }

        var tempDir = Path.Combine(config.OutputDir, ".workers", config.Suite + "_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);

        var allOutcomes = new ConcurrentBag<FileTestOutcome>();
        var chunkCounter = 0;

        try
        {
            var tasks = Enumerable.Range(0, workerCount)
                .Select(workerSlot => RunWorkerLoopAsync(
                    workerSlot,
                    config,
                    baselineMap,
                    workQueue,
                    tempDir,
                    allOutcomes,
                    () => Interlocked.Increment(ref chunkCounter)))
                .ToArray();

            await Task.WhenAll(tasks);
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
                var parentWorkers = Path.Combine(config.OutputDir, ".workers");
                if (Directory.Exists(parentWorkers) && !Directory.EnumerateFileSystemEntries(parentWorkers).Any())
                {
                    Directory.Delete(parentWorkers, recursive: false);
                }
            }
            catch
            {
            }
        }

        return allOutcomes
            .OrderBy(o => o.PdfName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(o => o.InputPath, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static int RunWorkerMode(string manifestPath, string workerResultPath)
    {
        Console.OutputEncoding = Encoding.UTF8;
        var manifest = JsonSerializer.Deserialize<WorkerManifest>(File.ReadAllText(manifestPath), JsonOptions)
            ?? throw new InvalidDataException($"Unable to read worker manifest: {manifestPath}");

        var config = new SuiteRunConfig
        {
            Suite = manifest.Suite,
            DataDir = manifest.DataDir,
            OutputDir = manifest.OutputDir,
            PdfsDir = manifest.PdfsDir,
            Ppp = manifest.Ppp,
            CompareMode = manifest.CompareMode,
            MaxPages = manifest.MaxPages,
            KeepOutputs = manifest.KeepOutputs,
            AlwaysDumpOverlays = manifest.AlwaysDumpOverlays,
            Strict = manifest.Strict,
            Workers = 1
        };

        var baselineMap = SuiteExecutor.LoadBaseline(config.DataDir, config.Suite);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(workerResultPath)) ?? config.OutputDir);

        using var resultStream = new FileStream(workerResultPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
        using var resultWriter = new StreamWriter(resultStream, Encoding.UTF8);

        SuiteExecutor.RunBatchInProcess(
            config,
            manifest.PdfPaths,
            baselineMap,
            manifest.WorkerId,
            onStartPdf: pdf =>
            {
                Console.Out.WriteLine(StartPrefix + pdf);
                Console.Out.Flush();
            },
            onCompletedOutcome: outcome =>
            {
                resultWriter.WriteLine(JsonSerializer.Serialize(outcome));
                resultWriter.Flush();
                Console.Out.WriteLine(DonePrefix + outcome.InputPath);
                Console.Out.Flush();
            },
            consoleProgress: false);

        return 0;
    }

    private static async Task RunWorkerLoopAsync(
        int workerSlot,
        SuiteRunConfig config,
        Dictionary<string, ErrInfo> baselineMap,
        ConcurrentQueue<List<string>> queue,
        string tempDir,
        ConcurrentBag<FileTestOutcome> allOutcomes,
        Func<int> nextChunkId)
    {
        while (queue.TryDequeue(out var chunk))
        {
            var chunkId = nextChunkId();
            var workerId = $"w{workerSlot}_c{chunkId}";
            var manifestPath = Path.Combine(tempDir, $"{workerId}.manifest.json");
            var resultPath = Path.Combine(tempDir, $"{workerId}.res.jsonl");

            var manifest = new WorkerManifest
            {
                Suite = config.Suite,
                DataDir = config.DataDir,
                OutputDir = config.OutputDir,
                PdfsDir = config.PdfsDir,
                Ppp = config.Ppp,
                CompareMode = config.CompareMode,
                MaxPages = config.MaxPages,
                KeepOutputs = config.KeepOutputs,
                AlwaysDumpOverlays = config.AlwaysDumpOverlays,
                Strict = config.Strict,
                WorkerId = workerId,
                PdfPaths = chunk
            };

            File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest));

            var (exitCode, timedOut, currentPdf, lastStartUtc, stderrTail) = await InvokeWorkerProcessAsync(
                manifestPath,
                resultPath,
                config.TimeoutSec);

            var completedByPath = new Dictionary<string, FileTestOutcome>(StringComparer.OrdinalIgnoreCase);
            if (File.Exists(resultPath))
            {
                foreach (var line in File.ReadLines(resultPath))
                {
                    if (string.IsNullOrWhiteSpace(line))
                    {
                        continue;
                    }
                    try
                    {
                        var outcome = JsonSerializer.Deserialize<FileTestOutcome>(line, JsonOptions);
                        if (outcome != null)
                        {
                            completedByPath[outcome.InputPath] = outcome;
                            allOutcomes.Add(outcome);
                        }
                    }
                    catch
                    {
                    }
                }
            }

            var remaining = chunk.Where(p => !completedByPath.ContainsKey(p)).ToList();
            if (remaining.Count == 0)
            {
                continue;
            }

            // Identify the single offending PDF that crashed or timed out
            var offendingPdf = !string.IsNullOrEmpty(currentPdf) && !completedByPath.ContainsKey(currentPdf)
                ? currentPdf
                : remaining[0];

            var offendingName = Path.GetFileName(offendingPdf);
            baselineMap.TryGetValue(offendingName, out var baseline);

            var elapsedMs = (long)Math.Max(0, (DateTime.UtcNow - lastStartUtc).TotalMilliseconds);
            var status = timedOut ? TestStatus.Timeout : TestStatus.WorkerCrash;
            var failureMsg = timedOut
                ? $"Worker timed out after {config.TimeoutSec}s while processing {offendingName}."
                : $"Worker crashed (exit code {exitCode}) while processing {offendingName}."
                    + (string.IsNullOrWhiteSpace(stderrTail) ? string.Empty : $" Stderr: {stderrTail}");

            var errInfo = new ErrInfo
            {
                PdfName = offendingName,
                Status = status,
                Failure = true,
                FailureMsg = failureMsg,
                ErrCount = 1,
                Errs = new List<string> { failureMsg },
                FailedPages = new List<int>()
            };

            var (runResult, message, prevStatus) = TransitionClassifier.Classify(baseline, errInfo);
            allOutcomes.Add(new FileTestOutcome
            {
                Suite = config.Suite,
                PdfName = offendingName,
                InputPath = offendingPdf,
                RunResult = runResult,
                PreviousStatus = prevStatus,
                Info = errInfo,
                Message = message,
                DurationMs = elapsedMs,
                Artifacts = new ArtifactLinks()
            });

            // Re-enqueue remaining uncompleted PDFs individually so the rest of the chunk completes
            foreach (var nextPdf in remaining)
            {
                if (!string.Equals(nextPdf, offendingPdf, StringComparison.OrdinalIgnoreCase))
                {
                    queue.Enqueue(new List<string> { nextPdf });
                }
            }
        }
    }

    private static async Task<(int ExitCode, bool TimedOut, string? CurrentPdf, DateTime LastStartUtc, string StderrTail)> InvokeWorkerProcessAsync(
        string manifestPath,
        string resultPath,
        int timeoutSec)
    {
        var psi = CreateWorkerStartInfo(manifestPath, resultPath);
        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };

        var sync = new object();
        string? currentPdf = null;
        var lastActivityUtc = DateTime.UtcNow;
        var lastStartUtc = DateTime.UtcNow;
        var stderrLines = new Queue<string>();

        process.OutputDataReceived += (_, e) =>
        {
            if (string.IsNullOrEmpty(e.Data))
            {
                return;
            }

            lock (sync)
            {
                lastActivityUtc = DateTime.UtcNow;
                if (e.Data.StartsWith(StartPrefix, StringComparison.Ordinal))
                {
                    currentPdf = e.Data[StartPrefix.Length..];
                    lastStartUtc = DateTime.UtcNow;
                }
                else if (e.Data.StartsWith(DonePrefix, StringComparison.Ordinal))
                {
                    var donePath = e.Data[DonePrefix.Length..];
                    if (string.Equals(currentPdf, donePath, StringComparison.OrdinalIgnoreCase))
                    {
                        currentPdf = null;
                    }
                }
            }
        };

        process.ErrorDataReceived += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Data))
            {
                return;
            }

            lock (sync)
            {
                if (stderrLines.Count >= 12)
                {
                    stderrLines.Dequeue();
                }
                stderrLines.Enqueue(e.Data.Trim());
            }
        };

        if (!process.Start())
        {
            return (-1, false, null, DateTime.UtcNow, "Failed to start worker process.");
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        var timedOut = false;
        var timeoutSpan = timeoutSec > 0 ? TimeSpan.FromSeconds(timeoutSec) : TimeSpan.MaxValue;

        while (!process.HasExited)
        {
            await Task.Delay(150);

            DateTime activityCopy;
            lock (sync)
            {
                activityCopy = lastActivityUtc;
            }

            if (timeoutSec > 0 && DateTime.UtcNow - activityCopy > timeoutSpan)
            {
                timedOut = true;
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                }
                break;
            }
        }

        try
        {
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch
        {
        }

        string? finalCurrentPdf;
        DateTime finalStartUtc;
        string finalStderr;
        lock (sync)
        {
            finalCurrentPdf = currentPdf;
            finalStartUtc = lastStartUtc;
            finalStderr = string.Join(" | ", stderrLines);
        }

        return (process.HasExited ? process.ExitCode : -1, timedOut, finalCurrentPdf, finalStartUtc, finalStderr);
    }

    internal static ProcessStartInfo CreateWorkerStartInfo(string manifestPath, string resultPath)
    {
        var psi = new ProcessStartInfo
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        var currentProcess = Environment.ProcessPath;
        var currentBase = string.IsNullOrEmpty(currentProcess)
            ? string.Empty
            : Path.GetFileNameWithoutExtension(currentProcess);

        if (string.Equals(currentBase, "pdflexer.PdfiumRegressionTester", StringComparison.OrdinalIgnoreCase))
        {
            psi.FileName = currentProcess!;
        }
        else
        {
            var assemblyDll = typeof(WorkerCoordinator).Assembly.Location;
            var apphostCandidate = OperatingSystem.IsWindows()
                ? Path.ChangeExtension(assemblyDll, ".exe")
                : Path.Combine(Path.GetDirectoryName(assemblyDll) ?? string.Empty, Path.GetFileNameWithoutExtension(assemblyDll));

            if (!string.IsNullOrEmpty(apphostCandidate) && File.Exists(apphostCandidate))
            {
                psi.FileName = apphostCandidate;
            }
            else
            {
                psi.FileName = string.Equals(currentBase, "dotnet", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(currentProcess)
                    ? currentProcess
                    : "dotnet";
                psi.ArgumentList.Add(assemblyDll);
            }
        }

        psi.ArgumentList.Add("--worker");
        psi.ArgumentList.Add("--manifest");
        psi.ArgumentList.Add(manifestPath);
        psi.ArgumentList.Add("--worker-result");
        psi.ArgumentList.Add(resultPath);
        return psi;
    }
}
