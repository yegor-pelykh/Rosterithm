param(
    [string]$Output = "artifacts/publish/win-x64"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root "src/Rosterithm.Desktop/Rosterithm.Desktop.csproj"
$outputPath = if ([System.IO.Path]::IsPathRooted($Output)) { $Output } else { Join-Path $root $Output }
$outputPath = [System.IO.Path]::GetFullPath($outputPath)
$rootPath = [System.IO.Path]::GetPathRoot($outputPath)
$normalizedRoot = [System.IO.Path]::GetFullPath($root).TrimEnd('\', '/')
$normalizedOutput = $outputPath.TrimEnd('\', '/')
if ($normalizedOutput -ieq $rootPath.TrimEnd("\") -or $normalizedOutput -ieq $rootPath.TrimEnd("/")) {
    throw "Refusing to publish into a drive root: $outputPath"
}

if ($normalizedOutput -ieq $normalizedRoot) {
    throw "Refusing to publish into the repository root: $outputPath"
}

if ($normalizedRoot.StartsWith($normalizedOutput + [System.IO.Path]::DirectorySeparatorChar, [System.StringComparison]::OrdinalIgnoreCase)) {
    throw "Refusing to publish into an ancestor of the repository: $outputPath"
}

$artifactsPath = [System.IO.Path]::GetFullPath((Join-Path $normalizedRoot "artifacts")).TrimEnd('\', '/')
$insideRepository = $normalizedOutput.StartsWith($normalizedRoot + [System.IO.Path]::DirectorySeparatorChar, [System.StringComparison]::OrdinalIgnoreCase)
$insideArtifacts = $normalizedOutput.StartsWith($artifactsPath + [System.IO.Path]::DirectorySeparatorChar, [System.StringComparison]::OrdinalIgnoreCase) -or $normalizedOutput -ieq $artifactsPath
if ($insideRepository -and -not $insideArtifacts) {
    throw "Refusing to publish into repository sources outside the artifacts directory: $outputPath"
}

if (Test-Path $outputPath) {
    Get-ChildItem -LiteralPath $outputPath -Force | Remove-Item -Recurse -Force
}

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
    Get-ChildItem $runtimesDir -Directory | Where-Object { $_.Name -ne "win-x64" } | Remove-Item -Recurse -Force
}

$requiredFiles = @(
    "Rosterithm.Desktop.exe",
    "Rosterithm.Desktop.dll",
    "LLamaSharp.dll",
    "google-ortools-native.dll",
    "runtimes/win-x64/native/vulkan/ggml-vulkan.dll",
    "runtimes/win-x64/native/vulkan/ggml-base.dll",
    "runtimes/win-x64/native/vulkan/ggml.dll",
    "runtimes/win-x64/native/vulkan/llama.dll",
    "runtimes/win-x64/native/vulkan/mtmd.dll"
)
foreach ($rid in @("avx", "avx2", "avx512", "noavx")) {
    foreach ($file in @("ggml.dll", "ggml-base.dll", "ggml-cpu.dll", "llama.dll", "mtmd.dll")) {
        $requiredFiles += "runtimes/win-x64/native/$rid/$file"
    }
}
$missing = @()
foreach ($relative in $requiredFiles) {
    if (-not (Test-Path (Join-Path $outputPath $relative))) {
        $missing += $relative
    }
}

if ($missing.Count -gt 0) {
    throw ("Publish output is missing required files: " + ($missing -join ", "))
}

$files = @(Get-ChildItem $outputPath -Recurse -File)
$totalMb = [math]::Round((($files | Measure-Object Length -Sum).Sum / 1MB), 1)
Write-Host "Published Rosterithm to $outputPath ($totalMb MB, $($files.Count) files)."
Write-Host "The Qwen3.5-9B GGUF model is not included; choose or download it in Rosterithm settings."
