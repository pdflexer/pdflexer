param(
    [string]$Type = "model-rebuild",
    [string]$Pdfs = "$PSScriptRoot/../../test/pdfs/pdfjs",
    [string]$Output = "$PSScriptRoot/../../test/results/$Type",
    [int]$Workers = 8,
    [int]$Ppp = 2,
    [ValidateSet("exact", "visual")]
    [string]$CompareMode = "exact",
    [int]$TimeoutSec = 60,
    [switch]$IncludeNeedRepair = $true,
    [switch]$Strict = $true,
    [switch]$KeepOutputs = $false
)

$ErrorActionPreference = "Stop"
Push-Location $PSScriptRoot
try {
    dotnet build -c Release -f net10.0 -m:1 -nr:false
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    $cliArgs = @(
        "run", "-c", "Release", "-f", "net10.0", "--no-build", "--",
        "--type", $Type,
        "--data", $PSScriptRoot,
        "--pdfs", [IO.Path]::GetFullPath($Pdfs),
        "--output", [IO.Path]::GetFullPath($Output),
        "--workers", $Workers.ToString(),
        "--ppp", $Ppp.ToString(),
        "--compare-mode", $CompareMode,
        "--timeout-sec", $TimeoutSec.ToString()
    )

    if ($IncludeNeedRepair) { $cliArgs += "--include-need-repair" }
    if ($Strict) { $cliArgs += "--strict" }
    if ($KeepOutputs) { $cliArgs += "--keep-outputs" }

    & dotnet @cliArgs
    exit $LASTEXITCODE
}
finally {
    Pop-Location
}
