<#
.SYNOPSIS
    Builds the Open-LeanPrint installer (.msi).

.DESCRIPTION
    Publishes the desktop app self-contained, then packages it with WiX.

    Installing also creates the virtual printer. That runs as the installing
    user rather than SYSTEM (Impersonate="yes"), because the print stack refuses
    Add-Printer from SYSTEM even when elevated.

    WiX comes from NuGet, so nothing has to be installed first - the .NET SDK is
    enough.

.PARAMETER Runtime
    Target runtime identifier. Default: this machine's architecture.

.PARAMETER Output
    Where to copy the finished .msi. Default: dist\ in the repository root,
    which is git-ignored. The file is pinned so a synced folder keeps it local.

.PARAMETER Culture
    Language of the installer's own dialogs: en-US (default) or de-DE. The app
    inside is the same either way and follows the Windows display language.

.PARAMETER CertificateSubject
    Sign the installer with this certificate from your store, e.g.
    "CN=Your Name". Unsigned installers make Windows SmartScreen
    complain, so this is worth doing even for your own machines.

.EXAMPLE
    .\Build-Installer.ps1 -CertificateSubject "CN=Your Name"
#>
[CmdletBinding()]
param(
    [string]$Runtime,
    [string]$Output,
    [ValidateSet("en-US", "de-DE")]
    [string]$Culture = "en-US",
    [string]$CertificateSubject
)

$ErrorActionPreference = "Stop"

if (-not $Runtime) {
    $arch = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant()
    $Runtime = "win-$arch"
}

$repo = Split-Path -Parent $PSScriptRoot
$installer = Join-Path $repo "installer"
$publish = Join-Path $installer "publish"
if (-not $Output) { $Output = Join-Path $repo "dist" }

# Every build needs a file version of its own. Windows Installer skips a
# packaged file whose version is not higher than the installed one, so rebuilding
# without this leaves the old binaries in place and the new code never runs.
# Days-then-minutes keeps it rising, and both parts stay inside the 16 bits a
# version field allows. TimeSpan.Days truncates; [int] on TotalDays would round,
# so an evening build and the next morning's could share a day number and the
# newer one would lose the comparison.
$now = (Get-Date).ToUniversalTime()
$stamp = "{0}.{1}" -f ($now - [datetime]"2026-01-01").Days, ($now.Hour * 60 + $now.Minute)

Write-Host "Building the Open-LeanPrint installer" -ForegroundColor Cyan
Write-Host "  runtime : $Runtime"
Write-Host "  language: $Culture"

# --- 1. the app itself ------------------------------------------------------
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
dotnet publish (Join-Path $repo "src\OpenLeanPrint.App\OpenLeanPrint.App.csproj") `
    --configuration Release --runtime $Runtime --self-contained true `
    -p:DebugType=None -p:BuildStamp=$stamp --output $publish | Out-Null
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed." }

# The console host goes in too. Printer setup runs as SYSTEM in session 0,
# where a WPF process has no desktop to start on - a console host does. Both
# publish into the same folder and share the one copy of the runtime.
dotnet publish (Join-Path $repo "src\OpenLeanPrint.Capture.Host\OpenLeanPrint.Capture.Host.csproj") `
    --configuration Release --runtime $Runtime --self-contained true `
    -p:DebugType=None -p:BuildStamp=$stamp --output $publish | Out-Null
if ($LASTEXITCODE -ne 0) { throw "publishing the capture host failed." }

$exe = Join-Path $publish "OpenLeanPrint.exe"
if (-not (Test-Path $exe)) { throw "Expected $exe after publishing." }
Write-Host "  published $((Get-ChildItem $publish -Recurse -File).Count) files"

# --- 2. the licence shown by the installer ----------------------------------
# WiX wants RTF; the repository keeps plain MIT text.
$license = Get-Content (Join-Path $repo "LICENSE") -Raw
$escaped = $license -replace '\\', '\\\\' -replace '([{}])', '\$1' -replace "`r`n", '\par '
@"
{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset0 Segoe UI;}}
\f0\fs18 $escaped
}
"@ | Set-Content (Join-Path $installer "License.rtf") -Encoding ASCII

# --- 3. the package ---------------------------------------------------------
$version = ([xml](Get-Content (Join-Path $repo "Directory.Build.props"))).Project.PropertyGroup.Version
if (-not $version) { $version = "0.0.0" }
Write-Host "  version : $version"
Write-Host "  build   : $stamp   (in the file version, so installing replaces the old binaries)"

# The product code has to follow the version: one that never changes makes
# upgrading impossible (Windows skips a package whose code is already installed
# and refuses with 1638), and one that changes per build makes the uninstall GUID
# a moving target. Same family prefix as the upgrade code, version spelled out in
# the last group. The German package is a product of its own to Windows, hence
# its own family - with the same code it could not replace the English one.
$family = if ($Culture -eq "de-DE") { "7422" } else { "7421" }
$parts = ($version -split "[.+-]")[0..2] | ForEach-Object { "{0:0000}" -f [int]$_ }
$productCode = "6f4c6e50-7072-696e-$family-{0}" -f ($parts -join "")
Write-Host "  product : {$($productCode.ToUpperInvariant())}"

# The package platform decides where ProgramFiles6432Folder points: an x86
# package would put an arm64 build into "Program Files (x86)".
$platform = switch -Wildcard ($Runtime) {
    "*arm64" { "arm64" }
    "*x64"   { "x64" }
    default  { "x86" }
}
Write-Host "  platform: $platform"

dotnet build (Join-Path $installer "OpenLeanPrint.Installer.wixproj") `
    --configuration Release -v minimal -p:ProductVersion=$version -p:ProductCode=$productCode -p:Platform=$platform -p:Cultures=$Culture
if ($LASTEXITCODE -ne 0) { throw "The WiX build failed." }

$msi = Get-ChildItem (Join-Path $installer "bin") -Recurse -Filter "OpenLeanPrint.msi" |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (-not $msi) { throw "No .msi was produced." }

New-Item -ItemType Directory -Force -Path $Output | Out-Null
$suffix = if ($Culture -eq "en-US") { "" } else { "-" + $Culture.Substring(0, 2) }
$target = Join-Path $Output "Open-LeanPrint-$Runtime$suffix.msi"
Copy-Item $msi.FullName $target -Force

# --- 4. signing -------------------------------------------------------------
if ($CertificateSubject) {
    $packages = (dotnet nuget locals global-packages --list) -replace '^global-packages:\s*', ''
    $signtool = Get-ChildItem (Join-Path $packages.Trim() "microsoft.windows.sdk.buildtools") -Recurse -Filter signtool.exe |
        Where-Object { $_.DirectoryName -like "*\x64" } | Sort-Object FullName -Descending | Select-Object -First 1
    if (-not $signtool) { throw "signtool.exe not found - run scripts\Build-Msix.ps1 once to restore it." }

    & $signtool.FullName sign /fd SHA256 /n ($CertificateSubject -replace '^CN=', '') $target | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Signing failed." }
    Write-Host "  signed with $CertificateSubject"
}

# --- 5. keep the file on this machine ----------------------------------------
# dist\ often sits inside OneDrive. Pinning costs one line and removes any
# question about whether the bytes are actually here when the installer runs.
& attrib.exe +P -U $target 2>$null
$attributes = (Get-Item $target).Attributes
if ($attributes -band 0x00400000) {   # FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS
    Write-Warning ("$target is still a cloud placeholder. Copy it somewhere local " +
                   "before installing, or Windows will refuse to open it.")
}

$size = [math]::Round((Get-Item $target).Length / 1MB, 1)
Write-Host ""
Write-Host "Done: $target ($size MB)" -ForegroundColor Green
Write-Host "Installing it sets up the virtual printer as well - nothing further to do."
Write-Host ""
Write-Host "  install  : msiexec /i `"$target`" /qb"
Write-Host "  uninstall: msiexec /x {$($productCode.ToUpperInvariant())} /qb"
Write-Host "That uninstall line holds for every build of $version. Installing over an"
Write-Host "older version upgrades it; no need to remove anything first."
