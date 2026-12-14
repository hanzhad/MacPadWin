[CmdletBinding()]
param(
    [string]$IsccPath = (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe")
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot

function Invoke-Step {
    param(
        [Parameter(Mandatory = $true)][string]$Name,
        [Parameter(Mandatory = $true)][scriptblock]$Command
    )

    Write-Host "==> $Name" -ForegroundColor Cyan
    & $Command
    if ($LASTEXITCODE -ne 0) {
        throw "Step '$Name' failed with exit code $LASTEXITCODE."
    }
}

Push-Location $repoRoot
try {
    $driverInf = Join-Path $repoRoot "drivers\AMD64\AmtPtpDevice.inf"
    if (-not (Test-Path $driverInf)) {
        throw "Missing driver payload at '$driverInf'. Run scripts\fetch-driver.ps1 first."
    }

    if (-not (Test-Path $IsccPath)) {
        $fallbackIscc = Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe"
        if (Test-Path $fallbackIscc) {
            $IsccPath = $fallbackIscc
        } else {
            throw "Inno Setup compiler (ISCC.exe) not found at '$IsccPath'."
        }
    }

    $distDir = Join-Path $repoRoot "dist"
    New-Item -ItemType Directory -Force -Path $distDir | Out-Null

    Invoke-Step -Name "dotnet restore" -Command {
        dotnet restore MacPadWin.sln
    }

    Invoke-Step -Name "dotnet build (Release)" -Command {
        dotnet build MacPadWin.sln -c Release
    }

    Invoke-Step -Name "dotnet test (Release)" -Command {
        dotnet test MacPadWin.sln -c Release
    }

    Invoke-Step -Name "dotnet publish (win-x64 single-file)" -Command {
        dotnet publish src\MacPadWin\MacPadWin.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true
    }

    Invoke-Step -Name "Inno Setup compile (MacPadWin.iss)" -Command {
        & $IsccPath installer\MacPadWin.iss
    }

    $publishedExe = Join-Path $repoRoot "src\MacPadWin\bin\Release\net8.0-windows\win-x64\publish\MacPadWin.exe"
    $setupExe = Join-Path $repoRoot "dist\MacPadWin-Setup.exe"

    if (-not (Test-Path $publishedExe)) {
        throw "Expected published binary not found: $publishedExe"
    }
    if (-not (Test-Path $setupExe)) {
        throw "Expected installer binary not found: $setupExe"
    }

    $exeInfo = Get-Item $publishedExe
    $setupInfo = Get-Item $setupExe

    Write-Host ""
    Write-Host "Build succeeded:" -ForegroundColor Green
    Write-Host "  Tray app : $($exeInfo.FullName) ($([Math]::Round($exeInfo.Length / 1MB, 2)) MB)"
    Write-Host "  Installer: $($setupInfo.FullName) ($([Math]::Round($setupInfo.Length / 1MB, 2)) MB)"
}
finally {
    Pop-Location
}
