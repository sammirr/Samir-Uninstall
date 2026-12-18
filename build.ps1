# Samir Uninstaller build script.
# Called by the GitHub workflow. All build logic lives here, so the workflow itself never needs to change.
# Output: out/SamirUninstaller-Setup-<version>.exe  (the only deliverable)
$ErrorActionPreference = 'Stop'

$version = (Get-Content app_version.txt -TotalCount 1).Trim()
Write-Host "Building Samir Uninstaller $version"

# 1) Single-file exe
$repo = $env:GITHUB_REPOSITORY   # e.g. "owner/SamirUninstaller" - used by the in-app updater
dotnet publish SamirUninstaller.csproj -c Release -r win-x64 -o publish -p:Version=$version -p:UpdateRepo=$repo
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
