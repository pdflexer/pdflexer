using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Diagnosers;
using BenchmarkDotNet.Exporters;
using BenchmarkDotNet.Exporters.Csv;
using BenchmarkDotNet.Exporters.Json;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Running;
using BenchmarkDotNet.Toolchains.InProcess.Emit;
using System;
using System.Collections.Generic;
using System.Linq;

namespace PdfLexer.Benchmarks
{
    internal static class Program
    {
        private enum BenchmarkProfile
        {
            Smoke,
            Ci,
            Full
        }

        [System.Runtime.CompilerServices.ModuleInitializer]
        internal static void InitLicenses()
        {
            // PdfSharp 6.5.0 introduced dual licensing (AGPLv3 or Commercial) requiring explicit declaration.
            PdfSharp.PdfSharpLicense.SetAgplLicense();
        }

        private static int Main(string[] args)
        {
            BenchmarkCorpus.EnsureInitialized();

            if (!TryParseCustomArgs(args, out var profile, out var inProcess, out var bdnArgs))
            {
                return 2;
            }

            var config = BuildConfig(profile, inProcess);
            var summaries = BenchmarkSwitcher
                .FromAssembly(typeof(Program).Assembly)
                .Run(bdnArgs, config)
                .ToList();

            if (summaries.Count == 0)
            {
                return 0;
            }

            bool hasErrors = false;
            foreach (var summary in summaries)
            {
                if (summary.HasCriticalValidationErrors)
                {
                    Console.Error.WriteLine($"Critical validation errors in {summary.Title}");
                    hasErrors = true;
                }

                foreach (var report in summary.Reports)
                {
                    if (!report.Success || report.ResultStatistics == null)
                    {
                        Console.Error.WriteLine($"Benchmark failed or produced NA results: {report.BenchmarkCase.DisplayInfo}");
                        hasErrors = true;
                    }
                }
            }

            return hasErrors ? 1 : 0;
        }

        private static bool TryParseCustomArgs(
            string[] args,
            out BenchmarkProfile profile,
            out bool inProcess,
            out string[] remainingArgs)
        {
            profile = BenchmarkProfile.Ci;
            inProcess = false;
            var rest = new List<string>(args.Length);

            for (int i = 0; i < args.Length; i++)
            {
                var arg = args[i];
                if (arg.Equals("--profile", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 >= args.Length || !TryParseProfile(args[++i], out profile))
                    {
                        Console.Error.WriteLine("Invalid or missing value for --profile. Expected: smoke | ci | full.");
                        remainingArgs = Array.Empty<string>();
                        return false;
                    }
                }
                else if (arg.StartsWith("--profile=", StringComparison.OrdinalIgnoreCase))
                {
                    var val = arg.Substring("--profile=".Length);
                    if (!TryParseProfile(val, out profile))
                    {
                        Console.Error.WriteLine($"Invalid --profile value '{val}'. Expected: smoke | ci | full.");
                        remainingArgs = Array.Empty<string>();
                        return false;
                    }
                }
                else if (arg.Equals("--in-process", StringComparison.OrdinalIgnoreCase))
                {
                    inProcess = true;
                }
                else
                {
                    rest.Add(arg);
                }
            }

            remainingArgs = rest.ToArray();
            return true;
        }

        private static bool TryParseProfile(string value, out BenchmarkProfile profile)
        {
            switch (value?.Trim().ToLowerInvariant())
            {
                case "smoke":
                    profile = BenchmarkProfile.Smoke;
                    return true;
                case "ci":
                    profile = BenchmarkProfile.Ci;
                    return true;
                case "full":
                    profile = BenchmarkProfile.Full;
                    return true;
                default:
                    profile = BenchmarkProfile.Ci;
                    return false;
            }
        }

        private static ManualConfig BuildConfig(BenchmarkProfile profile, bool inProcess)
        {
            var config = ManualConfig.CreateEmpty();
            config.AddLogger(DefaultConfig.Instance.GetLoggers().ToArray());
            config.AddColumnProvider(DefaultConfig.Instance.GetColumnProviders().ToArray());
            config.AddAnalyser(DefaultConfig.Instance.GetAnalysers().ToArray());
            config.AddValidator(DefaultConfig.Instance.GetValidators().ToArray());

            config.AddExporter(JsonExporter.Full);
            config.AddExporter(MarkdownExporter.GitHub);
            config.AddExporter(CsvExporter.Default);
            config.AddDiagnoser(MemoryDiagnoser.Default);

            Job job = profile switch
            {
                BenchmarkProfile.Smoke => Job.ShortRun
                    .WithId("Smoke")
                    .WithLaunchCount(1)
                    .WithWarmupCount(1)
                    .WithIterationCount(1)
                    .WithInvocationCount(1)
                    .WithUnrollFactor(1)
                    .WithToolchain(InProcessEmitToolchain.Instance),
                BenchmarkProfile.Ci => Job.ShortRun
                    .WithId("CI")
                    .WithLaunchCount(1)
                    .WithWarmupCount(3)
                    .WithIterationCount(10),
                BenchmarkProfile.Full => Job.ShortRun
                    .WithId("Full")
                    .WithLaunchCount(1)
                    .WithWarmupCount(5)
                    .WithIterationCount(25),
                _ => throw new ArgumentOutOfRangeException(nameof(profile), profile, null)
            };

            if (inProcess && profile != BenchmarkProfile.Smoke)
            {
                job = job.WithToolchain(InProcessEmitToolchain.Instance);
            }

            if (profile != BenchmarkProfile.Smoke)
            {
                config.AddDiagnoser(ExceptionDiagnoser.Default);
            }

            config.AddJob(job);
            return config;
        }
    }
}
