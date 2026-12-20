$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot

Push-Location $root
try {
    dotnet tool restore
    if ($LASTEXITCODE -ne 0) {
        exit $LASTEXITCODE
    }

    dotnet csharpier format .
    if ($LASTEXITCODE -ne 0) {
        exit $LASTEXITCODE
    }

    dotnet xstyler -r -d "src" -c "Settings.XamlStyler" -l Minimal
    if ($LASTEXITCODE -ne 0) {
        exit $LASTEXITCODE
    }
}
finally {
    Pop-Location
}
