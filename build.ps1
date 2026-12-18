# Rasura build script.
# Called by the GitHub workflow. All build logic lives here, so the workflow itself never needs to change.
# Output: out/Rasura-Setup-<version>.exe  (the only deliverable)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

# 0) Sanity checks with clear messages (instead of a cryptic error later)
$required = @('Rasura.csproj', 'setup.iss', 'app_version.txt', 'app.ico', 'logo.png', 'app.manifest',
              'snd_click.wav', 'snd_open.wav', 'snd_done.wav', 'App.xaml', 'MainWindow.xaml', 'SplashWindow.xaml')
$missing = $required | Where-Object { -not (Test-Path $_) }
if ($missing) {
    throw "Missing in the repository root: $($missing -join ', '). Upload all files flat into the root (not inside a folder)."
}

# Files from older versions that may still be in the repository. Uploading new files never deletes old ones,
# and every *.cs / *.xaml in the root is compiled - so remove them from this build.
$obsolete = @('SettingsWindow.xaml', 'SettingsWindow.xaml.cs')   # settings window of 1.0 - 1.2 (now a page)
Get-ChildItem -File | Where-Object {
    ($obsolete -contains $_.Name) -or ($_.Extension -eq '.csproj' -and $_.Name -ne 'Rasura.csproj')
} | ForEach-Object {
    Write-Host "Ignoring old file: $($_.Name)"
    Remove-Item $_.FullName -Force
}

$version = (Get-Content app_version.txt -TotalCount 1).Trim()
if ($version -notmatch '^\d+\.\d+(\.\d+)?$') { throw "app_version.txt must contain a version like 1.8 (found '$version')" }
Write-Host "Building Rasura $version"

# 1) Single-file exe
$repo = $env:GITHUB_REPOSITORY   # e.g. "owner/Rasura" - used by the in-app updater
dotnet publish Rasura.csproj --nologo -c Release -r win-x64 -o publish -p:Version=$version -p:UpdateRepo=$repo
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

# 2) Inno Setup compiler (install it if the runner doesn't have it)
$iscc = @(
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1

if (-not $iscc) {
    Write-Host "Installing Inno Setup..."
    choco install innosetup -y --no-progress | Out-Host
    $iscc = @(
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
    ) | Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $iscc) { throw "ISCC.exe not found" }

# 3) Setup installer
if (Test-Path out) { Remove-Item out -Recurse -Force }
New-Item -ItemType Directory -Force -Path out | Out-Null
& $iscc "/DMyAppVersion=$version" setup.iss
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Get-ChildItem out | ForEach-Object { Write-Host "Built: $($_.Name)" }

# Pass the version to the workflow (artifact + release names)
if ($env:GITHUB_OUTPUT) { "version=$version" | Out-File -FilePath $env:GITHUB_OUTPUT -Append -Encoding utf8 }
