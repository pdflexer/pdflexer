param(
    [string]$Pdf = "$PSScriptRoot/../../test/pdfs/pdfjs/issue6387.pdf",
    [string]$Type = "text",
    [string]$Output = "$PSScriptRoot/../../test/results/manual",
    [int]$Ppp = 2,
    [switch]$Strict = $true
)

$ErrorActionPreference = "Stop"
Push-Location $PSScriptRoot
try {
    $cliArgs = @(
        "run", "-c", "Release", "-f", "net10.0", "--",
        "--type", $Type,
        "--data", $PSScriptRoot,
        "--pdf", [IO.Path]::GetFullPath($Pdf),
        "--output", [IO.Path]::GetFullPath($Output),
        "--ppp", $Ppp.ToString()
    )

    if ($Strict) { $cliArgs += "--strict" }

    & dotnet @cliArgs
    exit $LASTEXITCODE
}
finally {
    Pop-Location
}
