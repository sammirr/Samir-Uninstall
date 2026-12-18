# Samir Uninstaller build script.
# Called by the GitHub workflow. All build logic lives here, so the workflow itself never needs to change.
$ErrorActionPreference = 'Stop'

$version = (Get-Content app_version.txt -TotalCount 1).Trim()
Write-Host "Building Samir Uninstaller $version"

$repo = $env:GITHUB_REPOSITORY   # e.g. "owner/SamirUninstaller" — used by the in-app updater
dotnet publish SamirUninstaller.csproj -c Release -r win-x64 -o publish -p:Version=$version -p:UpdateRepo=$repo
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

New-Item -ItemType Directory -Force -Path out | Out-Null
Copy-Item publish/SamirUninstaller.exe "out/SamirUninstaller-$version.exe" -Force

# Pass the version to the workflow (artifact + release names)
if ($env:GITHUB_OUTPUT) { "version=$version" | Out-File -FilePath $env:GITHUB_OUTPUT -Append -Encoding utf8 }
