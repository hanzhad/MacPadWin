[CmdletBinding()]
param(
    [string]$Version = "v2.3",
    [string]$AssetName = "MT2FW11-amd64-20261111-MSSigned.zip",
    [string]$ExpectedSha256 = "cbcc67302e03b83733a3c4e42b1667e6ae3bfe333b33879cde2f4115a6608121"
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$driversDir = Join-Path $repoRoot "drivers"
$amd64Dir = Join-Path $driversDir "AMD64"
$manifestPath = Join-Path $driversDir "DRIVER_MANIFEST.json"
$downloadUrl = "https://github.com/vitoplantamura/MagicTrackpad2ForWindows/releases/download/$Version/$AssetName"

$tempRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("macpadwin-driver-" + [Guid]::NewGuid().ToString("N"))
$zipPath = Join-Path $tempRoot $AssetName
$extractDir = Join-Path $tempRoot "extract"

try {
    New-Item -ItemType Directory -Force -Path $tempRoot, $extractDir, $amd64Dir | Out-Null

    Write-Host "Downloading $downloadUrl ..."
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    Invoke-WebRequest -Uri $downloadUrl -OutFile $zipPath -UseBasicParsing

    $actualHash = (Get-FileHash -Path $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actualHash -ne $ExpectedSha256.ToLowerInvariant()) {
        throw "SHA-256 mismatch for $AssetName. Expected: $ExpectedSha256, Actual: $actualHash"
    }
    Write-Host "Verified ZIP SHA-256: $actualHash"

    Expand-Archive -Path $zipPath -DestinationPath $extractDir -Force

    $requiredFiles = @(
        "AmtPtpDevice.inf",
        "amtptpdevice.cat",
        "AmtPtpDeviceUsbUm.dll",
        "AmtPtpHidFilter.sys"
    )

    # Locate AMD64 directory inside extracted archive
    $sourceAmd64 = Get-ChildItem -Path $extractDir -Directory -Recurse |
        Where-Object { $_.Name -ieq "AMD64" } |
        Select-Object -First 1

    if (-not $sourceAmd64) {
        if (Test-Path (Join-Path $extractDir "AmtPtpDevice.inf")) {
            $sourceAmd64 = Get-Item $extractDir
        } else {
            throw "Could not locate AMD64 payload directory inside $AssetName"
        }
    }

    foreach ($fileName in $requiredFiles) {
        $src = Join-Path $sourceAmd64.FullName $fileName
        if (-not (Test-Path $src)) {
            throw "Missing required driver file in archive: $src"
        }
        $dst = Join-Path $amd64Dir $fileName
        Copy-Item -Path $src -Destination $dst -Force
    }

    $signedFiles = @(
        "amtptpdevice.cat",
        "AmtPtpDeviceUsbUm.dll",
        "AmtPtpHidFilter.sys"
    )

    $fileEntries = @()
    foreach ($fileName in $requiredFiles) {
        $targetPath = Join-Path $amd64Dir $fileName
        $sha = (Get-FileHash -Path $targetPath -Algorithm SHA256).Hash.ToLowerInvariant()
        $size = (Get-Item $targetPath).Length

        $sigStatus = $null
        $signerSubject = $null
        $thumbprint = $null

        if ($signedFiles -contains $fileName) {
            $sig = Get-AuthenticodeSignature -FilePath $targetPath
            if ($sig.Status -ne [System.Management.Automation.SignatureStatus]::Valid) {
                throw "Authenticode signature is not Valid for $fileName (Status=$($sig.Status), Message=$($sig.StatusMessage))"
            }
            $subject = $sig.SignerCertificate.Subject
            if ($subject -notlike "*Microsoft Windows Hardware Compatibility Publisher*") {
                throw "Unexpected signer subject for ${fileName}: $subject"
            }
            $sigStatus = $sig.Status.ToString()
            $signerSubject = $subject
            $thumbprint = $sig.SignerCertificate.Thumbprint
            Write-Host "Signature OK: $fileName -> $sigStatus ($subject)"
        }

        $fileEntries += [ordered]@{
            name = $fileName
            relativePath = "AMD64/$fileName"
            sizeBytes = $size
            sha256 = $sha
            signatureStatus = $sigStatus
            signerSubject = $signerSubject
            signerThumbprint = $thumbprint
        }
    }

    $manifest = [ordered]@{
        driverName = "MagicTrackpad2ForWindows"
        upstreamRepository = "https://github.com/vitoplantamura/MagicTrackpad2ForWindows"
        version = $Version
        assetName = $AssetName
        downloadUrl = $downloadUrl
        zipSha256 = $actualHash
        fetchedAtUtc = (Get-Date).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ")
        files = $fileEntries
    }

    $manifest | ConvertTo-Json -Depth 5 | Set-Content -Path $manifestPath -Encoding UTF8
    Write-Host "Wrote manifest: $manifestPath"
}
finally {
    if (Test-Path $tempRoot) {
        Remove-Item -Path $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
