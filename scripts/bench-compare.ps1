<#
.SYNOPSIS
    Run an A/B BenchmarkDotNet comparison between a base git ref and the current working tree.
.DESCRIPTION
    Checks out BaseRef into a temporary git worktree under .bench-worktrees/, builds both
    base and head in Release, runs filtered BenchmarkDotNet benchmarks with JsonExporter.Full,
    diffs latency (Mann-Whitney U / Welch t-test) and managed allocations via benchmarks/compare_bdn.py,
    and always cleans up the temporary worktree.
#>
[CmdletBinding()]
param(
    [string]$BaseRef = "main",
    [ValidateSet("smoke", "ci", "full")]
    [string]$Profile = "ci",
    [string]$Filter = "*",
    [string[]]$Categories = @("Internal"),
    [string]$Framework = "net10.0",
    [switch]$InProcess,
    [switch]$OverlayBenchmarks,
    [string]$OutMarkdown = "",
    [string]$PythonExe = "",
    [double]$Alpha = 0.05,
    [double]$MinEffectPct = 3.0,
    [double]$AllocThresholdPct = 2.0,
    [switch]$FailOnRegression
)

$ErrorActionPreference = "Stop"

function Resolve-RepoRoot {
    $dir = (Get-Location).Path
    while ($dir) {
        if (Test-Path (Join-Path $dir "PdfLexer.sln")) {
            return $dir
        }
        $parent = Split-Path $dir -Parent
        if ($parent -eq $dir) { break }
        $dir = $parent
    }
    throw "Could not locate PdfLexer.sln from $((Get-Location).Path)."
}

function Resolve-Python([string]$Requested) {
    $candidates = @()
    if ($Requested) { $candidates += $Requested }
    $candidates += @(
        "python3",
        "python",
        "C:\Python313\python.exe",
        "C:\Python312\python.exe",
        "C:\Python311\python.exe"
    )

    foreach ($cand in $candidates) {
        if (-not $cand) { continue }
        $cmd = Get-Command $cand -ErrorAction SilentlyContinue
        $exe = if ($cmd) { $cmd.Source } elseif (Test-Path $cand) { $cand } else { $null }
        if (-not $exe) { continue }
        if ($exe -like "*\WindowsApps\*") { continue }
        try {
            $ver = & $exe --version 2>$null
            if ($LASTEXITCODE -eq 0 -and $ver -match "Python 3") {
                return $exe
            }
        } catch {
            continue
        }
    }
    throw "Python 3 executable not found. Pass -PythonExe <path>."
}

function Invoke-BuildBenchProject([string]$ProjPath, [string]$Tfm, [string]$NugetCache) {
    $projDir = Split-Path $ProjPath -Parent
    $assets = Join-Path $projDir "obj\project.assets.json"
    $hasReleaseRestore = (Test-Path $assets) -and (Select-String -Path $assets -Pattern "Microsoft.SourceLink.GitHub" -Quiet)
    if (-not $hasReleaseRestore) {
        Write-Host "Restoring $ProjPath (Release)..."
        if (Test-Path $NugetCache) {
            & dotnet restore $ProjPath -p:Configuration=Release --source $NugetCache --disable-build-servers -m:1
        }
        $hasReleaseRestore = (Test-Path $assets) -and (Select-String -Path $assets -Pattern "Microsoft.SourceLink.GitHub" -Quiet)
        if (-not $hasReleaseRestore -or $LASTEXITCODE -ne 0) {
            & dotnet restore $ProjPath -p:Configuration=Release
            if ($LASTEXITCODE -ne 0) { throw "dotnet restore failed for $ProjPath" }
        }
    }

    Write-Host "Building $ProjPath ($Tfm, Release)..."
    & dotnet build $ProjPath -c Release -f $Tfm --no-restore --disable-build-servers -p:UseSharedCompilation=false -m:1
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet build failed for $ProjPath"
    }
}

$repoRoot = Resolve-RepoRoot
$python = Resolve-Python $PythonExe
$baseSha = (& git -C $repoRoot rev-parse --verify $BaseRef 2>$null).Trim()
if ($LASTEXITCODE -ne 0 -or -not $baseSha) {
    throw "Unable to resolve git ref '$BaseRef'."
}

$runId = [Guid]::NewGuid().ToString("N").Substring(0, 8)
$worktreeRoot = Join-Path $repoRoot ".bench-worktrees"
$baseWorktree = Join-Path $worktreeRoot "base-$runId"
$artifactsRoot = Join-Path $worktreeRoot "artifacts-$runId"
$baseArtifacts = Join-Path $artifactsRoot "base"
$headArtifacts = Join-Path $artifactsRoot "head"
$nugetCache = Join-Path $env:USERPROFILE ".nuget\packages"

New-Item -ItemType Directory -Force -Path $worktreeRoot, $baseArtifacts, $headArtifacts | Out-Null

try {
    Write-Host "Creating temporary worktree for $BaseRef ($baseSha) at $baseWorktree..."
    & git -C $repoRoot worktree add --detach $baseWorktree $baseSha
    if ($LASTEXITCODE -ne 0) {
        throw "git worktree add failed for $BaseRef."
    }

    $headBenchDir = Join-Path $repoRoot "util\PdfLexer.Benchmarks"
    $baseBenchDir = Join-Path $baseWorktree "util\PdfLexer.Benchmarks"
    $baseProgram = Join-Path $baseBenchDir "Program.cs"
    $needsOverlay = $OverlayBenchmarks.IsPresent -or (-not (Test-Path $baseProgram)) -or (-not (Select-String -Path $baseProgram -Pattern "--profile" -Quiet))
    if ($needsOverlay) {
        Write-Host "Overlaying current benchmark harness sources onto base worktree (base commit predates --profile support or -OverlayBenchmarks requested)..."
        if (Test-Path $baseBenchDir) {
            Get-ChildItem $baseBenchDir -Force | Where-Object { $_.Name -notin @("bin", "obj", "BenchmarkDotNet.Artifacts") } | Remove-Item -Recurse -Force
        } else {
            New-Item -ItemType Directory -Force -Path $baseBenchDir | Out-Null
        }
        Get-ChildItem $headBenchDir -Force | Where-Object { $_.Name -notin @("bin", "obj", "BenchmarkDotNet.Artifacts") } | ForEach-Object {
            Copy-Item $_.FullName -Destination (Join-Path $baseBenchDir $_.Name) -Recurse -Force
        }
    }

    $baseProj = Join-Path $baseBenchDir "PdfLexer.Benchmarks.csproj"
    $headProj = Join-Path $headBenchDir "PdfLexer.Benchmarks.csproj"

    Invoke-BuildBenchProject $baseProj $Framework $nugetCache
    Invoke-BuildBenchProject $headProj $Framework $nugetCache

    $commonArgs = @("--profile", $Profile, "--filter", $Filter)
    if ($InProcess.IsPresent) {
        $commonArgs += "--in-process"
    }
    if ($Categories -and $Categories.Count -gt 0) {
        $commonArgs += "--anyCategories"
        $commonArgs += $Categories
    }

    Write-Host "Running BASE benchmarks ($BaseRef @ $($baseSha.Substring(0, 7)))..."
    Push-Location $baseWorktree
    try {
        & dotnet run --project $baseProj -c Release -f $Framework --no-build -- @commonArgs --artifacts $baseArtifacts
        if ($LASTEXITCODE -ne 0) { throw "Base benchmark run failed with exit code $LASTEXITCODE." }
    } finally {
        Pop-Location
    }

    Write-Host "Running HEAD benchmarks (working tree)..."
    Push-Location $repoRoot
    try {
        & dotnet run --project $headProj -c Release -f $Framework --no-build -- @commonArgs --artifacts $headArtifacts
        if ($LASTEXITCODE -ne 0) { throw "Head benchmark run failed with exit code $LASTEXITCODE." }
    } finally {
        Pop-Location
    }

    $compareScript = Join-Path $repoRoot "benchmarks\compare_bdn.py"
    $diffArgs = @(
        $compareScript,
        "--base", (Join-Path $baseArtifacts "results"),
        "--head", (Join-Path $headArtifacts "results"),
        "--alpha", $Alpha.ToString([System.Globalization.CultureInfo]::InvariantCulture),
        "--min-effect-pct", $MinEffectPct.ToString([System.Globalization.CultureInfo]::InvariantCulture),
        "--alloc-threshold-pct", $AllocThresholdPct.ToString([System.Globalization.CultureInfo]::InvariantCulture)
    )
    if ($OutMarkdown) {
        $diffArgs += @("--out", $OutMarkdown)
    }
    if ($FailOnRegression.IsPresent) {
        $diffArgs += "--fail-on-regression"
    }

    & $python @diffArgs
    if ($LASTEXITCODE -ne 0) {
        exit $LASTEXITCODE
    }
}
finally {
    Write-Host "Cleaning up temporary worktree and artifacts..."
    if (Test-Path $baseWorktree) {
        & git -C $repoRoot worktree remove --force $baseWorktree 2>$null | Out-Null
    }
    & git -C $repoRoot worktree prune 2>$null | Out-Null
    if (Test-Path $baseWorktree) {
        Remove-Item -Recurse -Force -ErrorAction SilentlyContinue $baseWorktree
    }
    if (Test-Path $artifactsRoot) {
        Remove-Item -Recurse -Force -ErrorAction SilentlyContinue $artifactsRoot
    }
    if ((Test-Path $worktreeRoot) -and -not (Get-ChildItem $worktreeRoot -Force -ErrorAction SilentlyContinue)) {
        Remove-Item -Force -ErrorAction SilentlyContinue $worktreeRoot
    }
}
