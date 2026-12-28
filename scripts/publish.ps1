# Builds the single file executable and its SHA-256 file in the publish folder.
# Used by the release workflow and for local builds: ./scripts/publish.ps1 -Tag v1.0.0
param([string]$Tag)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$name = 'renoise-xrns-manager'
if (-not $Tag) { $Tag = 'dev' }
if ($Tag -notmatch '^[A-Za-z0-9][A-Za-z0-9._+-]*$') { throw "The tag '$Tag' cannot be used in a file name." }
$version = if ($Tag -match '^v?(\d+\.\d+\.\d+([-+][A-Za-z0-9.+-]+)?)$') { $Matches[1] } elseif ($Tag -eq 'dev') { '0.0.0-dev' } else { throw "The tag '$Tag' is not a version such as v1.0.0." }

$build = Join-Path $root 'publish/build'
dotnet publish (Join-Path $root "src/$name") -c Release -r win-x64 --self-contained true -o $build `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:PublishTrimmed=false -p:DebugType=none `
    -p:RestoreLockedMode=true "-p:Version=$version"
if ($LASTEXITCODE) { exit $LASTEXITCODE }

$file = Join-Path $root "publish/$name-$Tag-windows.exe"
Copy-Item (Join-Path $build "$name.exe") $file -Force
$hash = (Get-FileHash $file -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText("$file.sha256", "$hash  $(Split-Path $file -Leaf)`n")
Write-Output "$file"
Write-Output "SHA-256: $hash"
