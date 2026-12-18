param(
    [string]$Output = "artifacts/publish/win-x64"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root "src/Rosterithm.Desktop/Rosterithm.Desktop.csproj"
$outputPath = if ([System.IO.Path]::IsPathRooted($Output)) { $Output } else { Join-Path $root $Output }

Push-Location $root
try {
    dotnet publish $project -c Release -r win-x64 --self-contained false -o $outputPath
    if ($LASTEXITCODE -ne 0) {
        exit $LASTEXITCODE
    }
}
finally {
    Pop-Location
}

$runtimesDir = Join-Path $outputPath "runtimes"
if (Test-Path $runtimesDir) {
    # LLamaSharp ships native assets for every RID; keep only win-x64 for this Windows x64 package.
    Get-ChildItem $runtimesDir -Directory | Where-Object { $_.Name -ne "win-x64" } | Remove-Item -Recurse -Force
}

$requiredFiles = @(
    "Rosterithm.Desktop.exe",
    "Rosterithm.Desktop.dll",
    "LLamaSharp.dll",
    "google-ortools-native.dll",
    "runtimes/win-x64/native/vulkan/ggml-vulkan.dll",
    "runtimes/win-x64/native/vulkan/llama.dll",
    "runtimes/win-x64/native/avx2/llama.dll",
    "runtimes/win-x64/native/noavx/llama.dll"
)
$missing = @()
foreach ($relative in $requiredFiles) {
    if (-not (Test-Path (Join-Path $outputPath $relative))) {
        $missing += $relative
    }
}

if ($missing.Count -gt 0) {
    Write-Error ("Publish output is missing required files: " + ($missing -join ", "))
    exit 1
}

$totalMb = [math]::Round(((Get-ChildItem $outputPath -Recurse -File | Measure-Object Length -Sum).Sum / 1MB), 1)
Write-Host "Published Rosterithm to $outputPath ($totalMb MB)."
Write-Host "The Qwen3.5-9B GGUF model is not included; choose or download it in Rosterithm settings."
