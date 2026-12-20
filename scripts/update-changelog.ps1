[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$Version,
    [string]$ReleaseNotesPath = "",
    [string]$GitCliffPath = ""
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$configPath = Join-Path $root "cliff.toml"
$gitCliffVersion = "2.14.2"
$gitCliffZipSha512 = "327128ad6eb6e93fc17d238a7f85a0acae8b5997d65cef608734ec3930032bea81e9f2d2156f506a0f5627eccd606321300a6f8715933cb0dee9c9b3772b95f1"

if ($Version -notmatch '^\d+\.\d+\.\d+$') {
    throw "Version must have the form X.Y.Z: $Version"
}

if (-not (Test-Path -LiteralPath $configPath)) {
    throw "git-cliff configuration not found: $configPath"
}

function Resolve-GitCliff {
    param([string]$RequestedPath)

    if ($RequestedPath) {
        if (-not (Test-Path -LiteralPath $RequestedPath)) {
            throw "git-cliff not found: $RequestedPath"
        }
        return (Resolve-Path -LiteralPath $RequestedPath).Path
    }

    $cacheRoot = $env:LOCALAPPDATA
    if (-not $cacheRoot) {
        $cacheRoot = [System.IO.Path]::GetTempPath()
    }
    $toolDir = Join-Path $cacheRoot ("Rosterithm\Tools\git-cliff\" + $gitCliffVersion)
    $exePath = Join-Path $toolDir "git-cliff.exe"
    if (Test-Path -LiteralPath $exePath) {
        return $exePath
    }

    New-Item -ItemType Directory -Force -Path $toolDir | Out-Null
    $zipPath = Join-Path $toolDir "git-cliff-$gitCliffVersion-x86_64-pc-windows-msvc.zip"
    $url = "https://github.com/orhun/git-cliff/releases/download/v$gitCliffVersion/git-cliff-$gitCliffVersion-x86_64-pc-windows-msvc.zip"
    Write-Host "Downloading git-cliff $gitCliffVersion..."
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    Invoke-WebRequest -Uri $url -OutFile $zipPath -UseBasicParsing

    $actualHash = (Get-FileHash -Algorithm SHA512 -Path $zipPath).Hash.ToLowerInvariant()
    if ($actualHash -ne $gitCliffZipSha512) {
        Remove-Item -LiteralPath $zipPath -Force -ErrorAction SilentlyContinue
        throw "git-cliff archive checksum mismatch: expected $gitCliffZipSha512, got $actualHash"
    }

    $extractDir = Join-Path $toolDir "extract"
    if (Test-Path -LiteralPath $extractDir) {
        Remove-Item -LiteralPath $extractDir -Recurse -Force
    }
    Expand-Archive -LiteralPath $zipPath -DestinationPath $extractDir -Force
    $downloaded = Get-ChildItem -Path $extractDir -Recurse -File -Filter "git-cliff.exe" | Select-Object -First 1
    if (-not $downloaded) {
        throw "git-cliff.exe was not found in the downloaded archive."
    }
    Move-Item -LiteralPath $downloaded.FullName -Destination $exePath -Force
    Remove-Item -LiteralPath $extractDir -Recurse -Force
    Remove-Item -LiteralPath $zipPath -Force
    return $exePath
}

$gitCliff = Resolve-GitCliff -RequestedPath $GitCliffPath
$tag = "v$Version"

$releaseNotesFull = ""
if ($ReleaseNotesPath) {
    if ([System.IO.Path]::IsPathRooted($ReleaseNotesPath)) {
        $releaseNotesFull = $ReleaseNotesPath
    }
    else {
        $releaseNotesFull = Join-Path (Get-Location).Path $ReleaseNotesPath
    }
    $releaseNotesFull = [System.IO.Path]::GetFullPath($releaseNotesFull)
    $releaseNotesDir = Split-Path -Parent $releaseNotesFull
    if ($releaseNotesDir) {
        New-Item -ItemType Directory -Force -Path $releaseNotesDir | Out-Null
    }
}

function Invoke-NativeCommand {
    param(
        [string]$FilePath,
        [string[]]$Arguments
    )

    $previousErrorAction = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    try {
        $output = & $FilePath @Arguments 2>$null
        $exitCode = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previousErrorAction
    }

    return [pscustomobject]@{
        ExitCode = $exitCode
        Output = $output
    }
}

function Invoke-GitCliff {
    param(
        [string]$WorkingDirectory,
        [string[]]$Arguments
    )

    Push-Location $WorkingDirectory
    try {
        $result = Invoke-NativeCommand -FilePath $gitCliff -Arguments $Arguments
        if ($result.ExitCode -ne 0) {
            throw "git-cliff failed with exit code $($result.ExitCode)."
        }
    }
    finally {
        Pop-Location
    }
}

Push-Location $root
try {
    $repoCheck = Invoke-NativeCommand -FilePath "git" -Arguments @("rev-parse", "--is-inside-work-tree")
    if ($repoCheck.ExitCode -ne 0) {
        throw "Not inside a git repository: $root"
    }

    $tagResult = Invoke-NativeCommand -FilePath "git" -Arguments @("rev-parse", "-q", "--verify", "refs/tags/$tag^{commit}")
    $hasTag = $tagResult.ExitCode -eq 0
    $tagCommit = ($tagResult.Output | Select-Object -First 1)
    $headResult = Invoke-NativeCommand -FilePath "git" -Arguments @("rev-parse", "HEAD")
    $headCommit = ($headResult.Output | Select-Object -First 1)
    $changelogPath = Join-Path $root "CHANGELOG.md"

    if ($hasTag) {
        if ($headCommit -eq $tagCommit) {
            Invoke-GitCliff -WorkingDirectory $root -Arguments @("-c", $configPath, "--output", $changelogPath)
            if ($releaseNotesFull) {
                Invoke-GitCliff -WorkingDirectory $root -Arguments @("-c", $configPath, "--current", "--strip", "header", "--output", $releaseNotesFull)
            }
        }
        else {
            $worktree = Join-Path ([System.IO.Path]::GetTempPath()) ("rosterithm-changelog-" + [Guid]::NewGuid().ToString("N"))
            $worktreeResult = Invoke-NativeCommand -FilePath "git" -Arguments @("worktree", "add", "--detach", $worktree, $tagCommit)
            if ($worktreeResult.ExitCode -ne 0) {
                throw "Failed to create a temporary worktree for $tag."
            }
            try {
                Invoke-GitCliff -WorkingDirectory $worktree -Arguments @("-c", $configPath, "--output", $changelogPath)
                if ($releaseNotesFull) {
                    Invoke-GitCliff -WorkingDirectory $worktree -Arguments @("-c", $configPath, "--current", "--strip", "header", "--output", $releaseNotesFull)
                }
            }
            finally {
                Invoke-NativeCommand -FilePath "git" -Arguments @("worktree", "remove", "--force", $worktree) | Out-Null
                if (Test-Path -LiteralPath $worktree) {
                    Remove-Item -LiteralPath $worktree -Recurse -Force -ErrorAction SilentlyContinue
                }
            }
        }
    }
    else {
        Invoke-GitCliff -WorkingDirectory $root -Arguments @("-c", $configPath, "--tag", $tag, "--output", $changelogPath)
        if ($releaseNotesFull) {
            Invoke-GitCliff -WorkingDirectory $root -Arguments @("-c", $configPath, "--unreleased", "--tag", $tag, "--strip", "header", "--output", $releaseNotesFull)
        }
    }
}
finally {
    Pop-Location
}

Write-Host "Updated CHANGELOG.md for $tag."
if ($releaseNotesFull) {
    Write-Host "Release notes written to $releaseNotesFull."
}
