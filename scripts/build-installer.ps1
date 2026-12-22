param(
    [string]$Version = "1.1.0",
    [switch]$SkipPublish
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$publishRelative = "artifacts/publish/win-x64"
$publishDir = Join-Path $root $publishRelative
$installerDir = Join-Path $root "artifacts/installer"
$wxsPath = Join-Path $installerDir "Rosterithm.wxs"
$msiPath = Join-Path $installerDir ("Rosterithm-{0}-x64.msi" -f $Version)
$upgradeCode = "B7D9D6B5-3F4B-4A6A-9C2D-6A7E5C8F1B24"
$appPublisher = "Yegor Pelykh"
$appDescription = "Local-first work schedule planner with a local LLM and OR-Tools CP-SAT"
$repositoryUrl = "https://github.com/yegor-pelykh/Rosterithm"
$appIconPath = Join-Path $root "src\Rosterithm.Desktop\Assets\app.ico"
if (-not (Test-Path $appIconPath)) {
    throw "Application icon not found: $appIconPath"
}
$appIconPath = (Resolve-Path $appIconPath).Path
if ($Version -notmatch '^\d+\.\d+\.\d+$') {
    throw "Version must have the form X.Y.Z: $Version"
}
$propsPath = Join-Path $root "Directory.Build.props"
$props = Get-Content $propsPath -Raw
if ($props -notmatch "<Version>$([regex]::Escape($Version))</Version>") {
    throw "Project version in Directory.Build.props does not match $Version"
}

if (-not $SkipPublish) {
    & (Join-Path $PSScriptRoot "publish-win-x64.ps1") -Output $publishRelative
    if ($LASTEXITCODE -ne 0) {
        exit $LASTEXITCODE
    }
}

$requiredPublishFiles = @(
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
        $requiredPublishFiles += "runtimes/win-x64/native/$rid/$file"
    }
}
$missingPublishFiles = @(
    $requiredPublishFiles | Where-Object { -not (Test-Path (Join-Path $publishDir $_)) }
)
if ($missingPublishFiles.Count -gt 0) {
    throw ("Publish output is incomplete in $publishDir. Missing: " + ($missingPublishFiles -join ", "))
}

New-Item -ItemType Directory -Path $installerDir -Force | Out-Null

Push-Location $root
try {
    dotnet tool restore | Out-Host
    if ($LASTEXITCODE -ne 0) {
        exit $LASTEXITCODE
    }
}
finally {
    Pop-Location
}

$publishFull = (Resolve-Path $publishDir).Path.TrimEnd("\")
$files = Get-ChildItem $publishFull -Recurse -File | Sort-Object FullName

function Get-ShortHash([string]$text, [int]$length = 12) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $bytes = $sha.ComputeHash([System.Text.Encoding]::UTF8.GetBytes("Rosterithm:" + $text))
        return ([System.BitConverter]::ToString($bytes).Replace("-", "").ToLowerInvariant()).Substring(0, $length)
    }
    finally {
        $sha.Dispose()
    }
}

function Get-StableGuid([string]$seed) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $bytes = $sha.ComputeHash([System.Text.Encoding]::UTF8.GetBytes("Rosterithm:" + $seed))
        $guidBytes = New-Object byte[] 16
        [System.Array]::Copy($bytes, $guidBytes, 16)
        $guidBytes[6] = ($guidBytes[6] -band 0x0F) -bor 0x40
        $guidBytes[8] = ($guidBytes[8] -band 0x3F) -bor 0x80
        return ([System.Guid]::new($guidBytes)).ToString("D").ToUpperInvariant()
    }
    finally {
        $sha.Dispose()
    }
}

function ConvertTo-XmlAttribute([string]$value) {
    return $value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace('"', "&quot;")
}

$directorySet = New-Object System.Collections.Generic.HashSet[string] ([System.StringComparer]::OrdinalIgnoreCase)
[void]$directorySet.Add("")

$fileRecords = New-Object System.Collections.Generic.List[object]
foreach ($file in $files) {
    $relative = $file.FullName.Substring($publishFull.Length + 1).Replace("\", "/")
    $parts = $relative.Split("/")
    $dirRelative = if ($parts.Length -gt 1) { ($parts[0..($parts.Length - 2)] -join "/") } else { "" }
    $current = ""
    if ($parts.Length -gt 1) {
        foreach ($part in $parts[0..($parts.Length - 2)]) {
            $current = if ($current.Length -eq 0) { $part } else { "$current/$part" }
            [void]$directorySet.Add($current)
        }
    }

    $fileRecords.Add([pscustomobject]@{
        Relative = $relative
        DirectoryRelative = $dirRelative
        Name = $parts[$parts.Length - 1]
    })
}

$directoryIds = @{ "" = "INSTALLFOLDER" }
foreach ($dirRelative in $directorySet) {
    if ($dirRelative.Length -gt 0) {
        $directoryIds[$dirRelative] = "dir_" + (Get-ShortHash $dirRelative 12)
    }
}

$childrenByParent = @{}
foreach ($dirRelative in $directorySet) {
    if ($dirRelative.Length -eq 0) { continue }
    $lastSlash = $dirRelative.LastIndexOf("/")
    $parent = if ($lastSlash -gt 0) { $dirRelative.Substring(0, $lastSlash) } else { "" }
    if (-not $childrenByParent.ContainsKey($parent)) {
        $childrenByParent[$parent] = New-Object System.Collections.Generic.List[string]
    }
    $childrenByParent[$parent].Add($dirRelative)
}

$wxs = New-Object System.Collections.Generic.List[string]
function Add-DirectoryChildren([string]$parent, [int]$indentLevel) {
    if (-not $childrenByParent.ContainsKey($parent)) { return }
    $indent = " " * $indentLevel
    foreach ($child in ($childrenByParent[$parent] | Sort-Object)) {
        $name = $child.Substring($child.LastIndexOf("/") + 1)
        $wxs.Add(("{0}<Directory Id=`"{1}`" Name=`"{2}`">" -f $indent, $directoryIds[$child], (ConvertTo-XmlAttribute $name)))
        Add-DirectoryChildren $child ($indentLevel + 2)
        $wxs.Add(("{0}</Directory>" -f $indent))
    }
}

$wxs.Add('<Wix xmlns="http://wixtoolset.org/schemas/v4/wxs">')
$wxs.Add(('  <Package Name="Rosterithm" Manufacturer="{0}" Version="{1}" UpgradeCode="{2}" Scope="perUser" Language="1033">' -f (ConvertTo-XmlAttribute $appPublisher), $Version, $upgradeCode))
$wxs.Add(('    <Icon Id="AppIcon" SourceFile="{0}" />' -f (ConvertTo-XmlAttribute $appIconPath)))
$wxs.Add('    <Property Id="ARPPRODUCTICON" Value="AppIcon" />')
$wxs.Add(('    <Property Id="ARPCOMMENTS" Value="{0}" />' -f (ConvertTo-XmlAttribute $appDescription)))
$wxs.Add(('    <Property Id="ARPHELPLINK" Value="{0}" />' -f (ConvertTo-XmlAttribute $repositoryUrl)))
$wxs.Add('    <Property Id="ARPNOMODIFY" Value="1" />')
$wxs.Add('    <MajorUpgrade DowngradeErrorMessage="A newer version of Rosterithm is already installed." />')
$wxs.Add('    <MediaTemplate EmbedCab="yes" />')
$wxs.Add('    <Property Id="DOTNET_DESKTOP_DIR">')
$wxs.Add('      <DirectorySearch Id="DotNetDesktopSearch" Path="[ProgramFiles64Folder]dotnet\shared\Microsoft.WindowsDesktop.App" Depth="0" />')
$wxs.Add('    </Property>')
$wxs.Add('    <Launch Condition="VersionNT64" Message="Rosterithm requires 64-bit Windows." />')
$wxs.Add('    <Launch Condition="Installed OR DOTNET_DESKTOP_DIR" Message="Rosterithm requires the .NET 10 Desktop Runtime (x64). Install it from https://dotnet.microsoft.com/download/dotnet/10.0 and run setup again." />')
$wxs.Add('    <StandardDirectory Id="LocalAppDataFolder">')
$wxs.Add('      <Directory Id="ProgramsFolder" Name="Programs">')
$wxs.Add('        <Directory Id="INSTALLFOLDER" Name="Rosterithm" />')
$wxs.Add('      </Directory>')
$wxs.Add('    </StandardDirectory>')
$wxs.Add('    <StandardDirectory Id="ProgramMenuFolder">')
$wxs.Add('      <Directory Id="ProgramMenuDir" Name="Rosterithm" />')
$wxs.Add('    </StandardDirectory>')
$wxs.Add('    <Feature Id="MainFeature" Title="Rosterithm" Level="1">')
$wxs.Add('      <ComponentGroupRef Id="AppFiles" />')
$wxs.Add('      <ComponentRef Id="StartMenuShortcut" />')
$wxs.Add('    </Feature>')
$wxs.Add('  </Package>')
$wxs.Add('  <Fragment>')
$wxs.Add('    <DirectoryRef Id="INSTALLFOLDER">')
Add-DirectoryChildren "" 6
$wxs.Add('    </DirectoryRef>')
$wxs.Add('  </Fragment>')
$wxs.Add('  <Fragment>')
$wxs.Add('    <ComponentGroup Id="AppFiles">')

foreach ($record in $fileRecords) {
    $hash = Get-ShortHash $record.Relative 12
    $componentId = "cmp_$hash"
    $fileId = "fil_$hash"
    $guid = Get-StableGuid $record.Relative
    $source = '$(var.PublishDir)\' + $record.Relative.Replace("/", "\")
    $directoryId = $directoryIds[$record.DirectoryRelative]
    $wxs.Add(('      <Component Id="{0}" Directory="{1}" Guid="{2}">' -f $componentId, $directoryId, $guid))
    $wxs.Add(('        <File Id="{0}" Source="{1}" KeyPath="yes" />' -f $fileId, (ConvertTo-XmlAttribute $source)))
    $wxs.Add('      </Component>')
}

$wxs.Add('    </ComponentGroup>')
$wxs.Add('  </Fragment>')
$wxs.Add('  <Fragment>')
$wxs.Add(('    <Component Id="StartMenuShortcut" Directory="ProgramMenuDir" Guid="{0}">' -f (Get-StableGuid "StartMenuShortcut")))
$wxs.Add('      <Shortcut Id="ApplicationStartMenuShortcut" Name="Rosterithm" Description="Rosterithm" Target="[INSTALLFOLDER]Rosterithm.Desktop.exe" WorkingDirectory="INSTALLFOLDER" Icon="AppIcon" />')
$wxs.Add('      <RemoveFolder Id="RemoveProgramMenuDir" Directory="ProgramMenuDir" On="uninstall" />')
$wxs.Add('      <RegistryValue Root="HKCU" Key="Software\Rosterithm" Name="StartMenuShortcut" Type="integer" Value="1" KeyPath="yes" />')
$wxs.Add('    </Component>')
$wxs.Add('  </Fragment>')
$wxs.Add('</Wix>')

[System.IO.File]::WriteAllLines($wxsPath, $wxs, [System.Text.UTF8Encoding]::new($false))
Write-Host "Generated WiX source: $wxsPath ($($fileRecords.Count) files)."

Push-Location $root
try {
    & dotnet tool run wix -- build $wxsPath -arch x64 -d "PublishDir=$publishFull" -o $msiPath
    if ($LASTEXITCODE -ne 0) {
        exit $LASTEXITCODE
    }
}
finally {
    Pop-Location
}

if (-not (Test-Path $msiPath)) {
    throw "Installer was not created: $msiPath"
}

$sizeMb = [math]::Round((Get-Item $msiPath).Length / 1MB, 1)
Write-Host "Built installer: $msiPath ($sizeMb MB)."
Write-Host "Install per-user (no admin): msiexec /i `"$msiPath`""
Write-Host "Uninstall: msiexec /x `"$msiPath`""
