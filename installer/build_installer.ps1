[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    [string]$SigningPrivateKeyPath = $env:VTMC_UPDATE_SIGNING_KEY,
    [switch]$NoRestore
)

$ErrorActionPreference = "Stop"
$rootDir = (Get-Item $PSScriptRoot).Parent.FullName
Set-Location $rootDir

Write-Host "============================================================" -ForegroundColor Cyan
Write-Host " VT Media Convert - Installer Build Script" -ForegroundColor Cyan
Write-Host "============================================================" -ForegroundColor Cyan

# 1. Publish to the staging directory. Never replace an executable that is running from this directory.
Write-Host "`n[1/4] Checking release staging directory..." -ForegroundColor Yellow
$publishDir = Join-Path $rootDir "publish\portable"
$portableExe = Join-Path $publishDir "VTMediaConvert.exe"
$resolvedPortableExe = [IO.Path]::GetFullPath($portableExe)
$runningApp = Get-Process -Name VTMediaConvert -ErrorAction SilentlyContinue
$inUseRelease = $runningApp | Where-Object {
    try { [string]::Equals([IO.Path]::GetFullPath($_.Path), $resolvedPortableExe, [StringComparison]::OrdinalIgnoreCase) }
    catch { $false }
}
if ($inUseRelease) {
    throw "A VT Media Convert instance is running from '$resolvedPortableExe'. Close that portable instance before rebuilding its files. Installed copies from other folders are unaffected."
}

# 2. Publish self-contained build
Write-Host "`n[2/4] Publishing application (dotnet publish self-contained win-x64)..." -ForegroundColor Yellow
$publishArgs = @("publish", "$rootDir\VTMediaConvert.csproj", "-c", $Configuration, "-r", "win-x64", "--self-contained", "true", "-o", $publishDir)
if ($NoRestore) {
    $publishArgs += "--no-restore"
}
dotnet @publishArgs

if ($LASTEXITCODE -ne 0) {
    Write-Error "dotnet publish failed with exit code: $LASTEXITCODE"
    exit 1
}

if (-not (Test-Path $portableExe)) {
    throw "Publish completed but expected executable was not found: $portableExe"
}
# ffprobe is downloaded by the app on demand; remove a copy left by an earlier publish.
$staleFfprobe = Join-Path $publishDir "tools\ffprobe.exe"
if (Test-Path $staleFfprobe) { Remove-Item -LiteralPath $staleFfprobe -Force }
# LibVLC plugin cache: without it every app start loads all ~320 plugin DLLs.
# Each step runs in a child process so the LibVLC DLLs are unlocked again before packaging.
Write-Host "Creating LibVLC plugin cache..." -ForegroundColor Yellow
$cacheScript = Join-Path $PSScriptRoot "vlc_plugin_cache.ps1"
$libVlcDir = Join-Path $publishDir "libvlc\win-x64"
$powerShellExe = (Get-Process -Id $PID).Path
& $powerShellExe -NoProfile -ExecutionPolicy Bypass -File $cacheScript -LibVlcDir $libVlcDir
if ($LASTEXITCODE -ne 0) { throw "Creating the LibVLC plugin cache failed." }
& $powerShellExe -NoProfile -ExecutionPolicy Bypass -File $cacheScript -LibVlcDir $libVlcDir -CheckOnly
if ($LASTEXITCODE -ne 0) { throw "The LibVLC plugin cache is not usable." }

$exeInfo = Get-Item $portableExe
$assemblyInfo = Get-Item -LiteralPath (Join-Path $publishDir "VTMediaConvert.dll")
$issVersionLine = Select-String -Path (Join-Path $rootDir "VTMediaConvert.iss") -Pattern '^#define MyAppVersion "([^"]+)"' | Select-Object -First 1
if (-not $issVersionLine -or $issVersionLine.Matches.Count -eq 0) {
    throw "Cannot determine application version from VTMediaConvert.iss."
}
$appVersion = $issVersionLine.Matches[0].Groups[1].Value
$productVersion = $exeInfo.VersionInfo.ProductVersion
if (-not $productVersion.StartsWith($appVersion, [StringComparison]::OrdinalIgnoreCase)) {
    throw "Version mismatch: installer script says $appVersion but executable metadata says '$productVersion'."
}
$manifest = [ordered]@{
    product = "VT Media Convert"
    version = $appVersion
    configuration = $Configuration
    runtime = "win-x64"
    executable = $exeInfo.Name
    executableSha256 = (Get-FileHash $portableExe -Algorithm SHA256).Hash
    executableLength = $exeInfo.Length
    assembly = $assemblyInfo.Name
    assemblySha256 = (Get-FileHash -LiteralPath $assemblyInfo.FullName -Algorithm SHA256).Hash
    assemblyLength = $assemblyInfo.Length
    builtAtUtc = [DateTime]::UtcNow.ToString("O")
}
[IO.File]::WriteAllText((Join-Path $publishDir "build-manifest.json"), ($manifest | ConvertTo-Json), [Text.UTF8Encoding]::new($false))

# 3. Locate ISCC.exe
Write-Host "`n[3/4] Locating Inno Setup Compiler (ISCC.exe)..." -ForegroundColor Yellow
$possiblePaths = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "$env:USERPROFILE\AppData\Local\Programs\Inno Setup 6\ISCC.exe",
    "C:\Program Files\Inno Setup 6\ISCC.exe",
    "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 5\ISCC.exe",
    "C:\Program Files (x86)\Inno Setup 5\ISCC.exe"
)

$isccPath = $null
foreach ($p in $possiblePaths) {
    if (Test-Path $p) {
        $isccPath = $p
        break
    }
}

if (-not $isccPath) {
    $cmd = Get-Command iscc.exe -ErrorAction SilentlyContinue
    if ($cmd) {
        $isccPath = $cmd.Source
    }
}

if (-not $isccPath) {
    Write-Error "Inno Setup Compiler (ISCC.exe) not found. Please install Inno Setup 6 via winget: winget install JRSoftware.InnoSetup"
    exit 1
}

Write-Host "Found Inno Setup at: $isccPath" -ForegroundColor Green

# 4. Compile Installer
Write-Host "`n[4/4] Compiling Inno Setup package..." -ForegroundColor Yellow
$issPath = Join-Path $rootDir "VTMediaConvert.iss"
$distDir = Join-Path $rootDir "dist\installer"
if (-not (Test-Path $distDir)) {
    New-Item -ItemType Directory -Path $distDir -Force | Out-Null
}

& "$isccPath" "$issPath"

if ($LASTEXITCODE -ne 0) {
    Write-Error "Inno Setup compilation failed with exit code: $LASTEXITCODE"
    exit 1
}

# 5. Package the same self-contained build as a portable update archive.
$portableDir = Join-Path $rootDir "dist\portable"
if (-not (Test-Path $portableDir)) {
    New-Item -ItemType Directory -Path $portableDir -Force | Out-Null
}
$portableArchive = Join-Path $portableDir "VTMediaConvert-Portable-$appVersion-win-x64.zip"
Compress-Archive -Path (Join-Path $publishDir "*") -DestinationPath $portableArchive -CompressionLevel Optimal -Force

# Publish checksums for both release artifacts so downloads can be verified.
$installerArtifact = Get-Item -LiteralPath (Join-Path $distDir "VTMediaConvert-Setup-$appVersion-win-x64.exe")
$releaseManifest = [ordered]@{
    product = "VT Media Convert"
    version = $appVersion
    runtime = "win-x64"
    builtAtUtc = [DateTime]::UtcNow.ToString("O")
    artifacts = @(
        [ordered]@{
            type = "installer"
            file = $installerArtifact.Name
            sha256 = (Get-FileHash $installerArtifact.FullName -Algorithm SHA256).Hash
            length = $installerArtifact.Length
        },
        [ordered]@{
            type = "portable-update"
            file = (Split-Path $portableArchive -Leaf)
            sha256 = (Get-FileHash $portableArchive -Algorithm SHA256).Hash
            length = (Get-Item $portableArchive).Length
        }
    )
}
$releaseManifestJson = $releaseManifest | ConvertTo-Json -Depth 5
$manifestPath = Join-Path $rootDir "dist\release-manifest.json"
[IO.File]::WriteAllText($manifestPath, $releaseManifestJson, [Text.UTF8Encoding]::new($false))
if (-not [string]::IsNullOrWhiteSpace($SigningPrivateKeyPath)) {
    if (-not (Test-Path -LiteralPath $SigningPrivateKeyPath -PathType Leaf)) {
        throw "Release signing key does not exist."
    }
    $manifestBytes = [IO.File]::ReadAllBytes($manifestPath)
    $privatePem = [IO.File]::ReadAllText($SigningPrivateKeyPath)
    $rsa = [Security.Cryptography.RSA]::Create()
    try {
        $rsa.ImportFromPem($privatePem)
        $signature = $rsa.SignData($manifestBytes, [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.RSASignaturePadding]::Pss)
        [IO.File]::WriteAllText("$manifestPath.sig", [Convert]::ToBase64String($signature))
    }
    finally {
        $rsa.Dispose()
        $privatePem = $null
    }
    Write-Host "Signed release manifest with the configured publisher key." -ForegroundColor Green
}
else {
    Write-Warning "No official publisher signing key configured. The manifest was generated unsigned and VT Media Convert will reject it for in-app updates."
}

Write-Host "`n============================================================" -ForegroundColor Green
Write-Host " INSTALLER BUILD COMPLETED SUCCESSFULLY!" -ForegroundColor Green
Write-Host "============================================================" -ForegroundColor Green

$sizeMB = [math]::Round($installerArtifact.Length / 1MB, 2)
Write-Host "Installer: $($installerArtifact.FullName)" -ForegroundColor Cyan
Write-Host "File Size: $sizeMB MB" -ForegroundColor Cyan
Write-Host "Portable update: $portableArchive" -ForegroundColor Cyan
Write-Host "Release manifest: $(Join-Path $rootDir 'dist\release-manifest.json')" -ForegroundColor Cyan
