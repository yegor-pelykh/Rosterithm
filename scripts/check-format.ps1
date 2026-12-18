$root = Split-Path -Parent $PSScriptRoot
$exitCode = 0

Push-Location $root
try {
    dotnet tool restore
    if ($LASTEXITCODE -ne 0) {
        exit $LASTEXITCODE
    }

    dotnet csharpier check .
    if ($LASTEXITCODE -ne 0) {
        $exitCode = 1
    }

    dotnet xstyler -r -d "src" -c "Settings.XamlStyler" -p -l Minimal
    if ($LASTEXITCODE -ne 0) {
        $exitCode = 1
    }
}
finally {
    Pop-Location
}

if ($exitCode -ne 0) {
    Write-Host "Formatting check failed. Run scripts/format.ps1 to fix."
    exit $exitCode
}

Write-Host "Formatting check passed."
