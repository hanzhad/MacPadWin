[CmdletBinding()]
param()

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$failures = [System.Collections.Generic.List[string]]::new()

function Assert-Condition {
    param(
        [Parameter(Mandatory = $true)][bool]$Condition,
        [Parameter(Mandatory = $true)][string]$Message
    )

    if ($Condition) {
        Write-Host "[PASS] $Message" -ForegroundColor Green
    } else {
        Write-Host "[FAIL] $Message" -ForegroundColor Red
        $failures.Add($Message)
    }
}

Push-Location $repoRoot
try {
    # 1. Verify driver files and Microsoft Authenticode signatures
    $amd64Dir = Join-Path $repoRoot "drivers\AMD64"
    $requiredDriverFiles = @(
        "AmtPtpDevice.inf",
        "amtptpdevice.cat",
        "AmtPtpDeviceUsbUm.dll",
        "AmtPtpHidFilter.sys"
    )

    Assert-Condition -Condition (Test-Path (Join-Path $repoRoot "drivers\DRIVER_MANIFEST.json")) -Message "drivers\DRIVER_MANIFEST.json exists"

    foreach ($file in $requiredDriverFiles) {
        $fullPath = Join-Path $amd64Dir $file
        Assert-Condition -Condition (Test-Path $fullPath) -Message "Driver file exists: drivers\AMD64\$file"
    }

    $signedDriverFiles = @(
        "amtptpdevice.cat",
        "AmtPtpDeviceUsbUm.dll",
        "AmtPtpHidFilter.sys"
    )

    foreach ($file in $signedDriverFiles) {
        $fullPath = Join-Path $amd64Dir $file
        if (Test-Path $fullPath) {
            $sig = Get-AuthenticodeSignature -FilePath $fullPath
            $isValid = ($sig.Status -eq [System.Management.Automation.SignatureStatus]::Valid) -and
                       ($null -ne $sig.SignerCertificate) -and
                       ($sig.SignerCertificate.Subject -like "*Microsoft Windows Hardware Compatibility Publisher*")
            Assert-Condition -Condition $isValid -Message "Authenticode signature valid (Microsoft Hardware Compatibility Publisher): $file"
        }
    }

    # 2. Verify license and documentation files
    foreach ($docFile in @("LICENSE", "LICENSE-MIT", "THIRD-PARTY-NOTICES.md", "README.md")) {
        $docPath = Join-Path $repoRoot $docFile
        $ok = (Test-Path $docPath) -and ((Get-Item $docPath).Length -gt 0)
        Assert-Condition -Condition $ok -Message "Documentation/license file exists and is non-empty: $docFile"
    }

    # 3. Verify published single-file MacPadWin.exe
    $publishedExe = Join-Path $repoRoot "src\MacPadWin\bin\Release\net8.0-windows\win-x64\publish\MacPadWin.exe"
    $exeOk = (Test-Path $publishedExe) -and ((Get-Item $publishedExe).Length -gt 10MB)
    Assert-Condition -Condition $exeOk -Message "Published single-file MacPadWin.exe exists (> 10 MB)"

    # 4. Verify compiled Inno Setup installer dist\MacPadWin-Setup.exe
    $setupExe = Join-Path $repoRoot "dist\MacPadWin-Setup.exe"
    $setupOk = (Test-Path $setupExe) -and ((Get-Item $setupExe).Length -gt 10MB)
    Assert-Condition -Condition $setupOk -Message "Compiled installer dist\MacPadWin-Setup.exe exists (> 10 MB)"

    # 5. Run unit tests
    Write-Host "==> Running dotnet test MacPadWin.sln -c Release" -ForegroundColor Cyan
    dotnet test MacPadWin.sln -c Release
    Assert-Condition -Condition ($LASTEXITCODE -eq 0) -Message "dotnet test MacPadWin.sln -c Release passed (exit code 0)"

    # 6. Verify MacPadWin-Setup.exe was NOT installed on the host machine
    $installDirs = @("$env:ProgramFiles\MacPadWin")
    if (${env:ProgramFiles(x86)}) {
        $installDirs += "${env:ProgramFiles(x86)}\MacPadWin"
    }
    foreach ($dir in $installDirs) {
        Assert-Condition -Condition (-not (Test-Path $dir)) -Message "Host clean: install directory does not exist ($dir)"
    }

    $uninstallPaths = @(
        "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*",
        "HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*"
    )
    $installedEntry = Get-ItemProperty -Path $uninstallPaths -ErrorAction SilentlyContinue |
        Where-Object { $_.DisplayName -eq "MacPadWin" }
    Assert-Condition -Condition ($null -eq $installedEntry) -Message "Host clean: no MacPadWin entry in Uninstall registry"

    $runProp = Get-ItemProperty -Path "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run" -Name "MacPadWin" -ErrorAction SilentlyContinue
    Assert-Condition -Condition ($null -eq $runProp) -Message "Host clean: no HKCU Run\MacPadWin autostart entry"

    $btParamProp = Get-ItemProperty -Path "HKLM:\SYSTEM\CurrentControlSet\Services\AmtPtpHidFilter\Parameters" -Name "AllowNonAdminAccess" -ErrorAction SilentlyContinue
    Assert-Condition -Condition ($null -eq $btParamProp) -Message "Host clean: no AmtPtpHidFilter AllowNonAdminAccess registry entry"

    $runningProc = Get-Process -Name "MacPadWin" -ErrorAction SilentlyContinue
    Assert-Condition -Condition ($null -eq $runningProc) -Message "Host clean: MacPadWin.exe is not running"

    Write-Host ""
    if ($failures.Count -gt 0) {
        throw "Package verification failed ($($failures.Count) check(s) failed)."
    }

    Write-Host "All package and clean-host checks passed." -ForegroundColor Green
}
finally {
    Pop-Location
}
