<#
Builds the release packages into dist\:

  ScumMap-<version>-full.zip            everything, for a first install
  ScumMap-<version>-update.zip          program files and data, without the map tiles;
                                        this is what the built-in updater downloads
  ScumMap-<version>-update.zip.sha256   checksum the updater verifies

The version comes from <Version> in ScumMap.csproj. With -Release the packages are
also published as GitHub release v<version> of the repository in <UpdateRepo>.
#>
param([switch]$Release)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
[xml]$project = Get-Content (Join-Path $root 'ScumMap.csproj')
# @(...) keeps a single match an array; indexing a bare string would return its first character.
$version = @($project.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ })[0]
$repo = @($project.Project.PropertyGroup | ForEach-Object { $_.UpdateRepo } | Where-Object { $_ })[0]
if (-not $version) { throw 'No <Version> in ScumMap.csproj.' }

$dist = Join-Path $root 'dist'
$app = Join-Path $dist 'ScumMap'
$updateStage = Join-Path $dist 'update'
foreach ($dir in $app, $updateStage) { if (Test-Path $dir) { Remove-Item $dir -Recurse -Force } }
New-Item -ItemType Directory -Force $dist | Out-Null

# Self-contained, so nobody has to install .NET to run it.
dotnet publish (Join-Path $root 'ScumMap.csproj') -c Release -r win-x64 --self-contained true -o $app -nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed.' }

# Personal settings and logs never ship.
foreach ($name in 'config.json', 'tracker.log') {
    $path = Join-Path $app $name
    if (Test-Path $path) { Remove-Item $path -Force }
}
foreach ($doc in 'README.md') { Copy-Item (Join-Path $root $doc) $app -Force }

Add-Type -AssemblyName System.IO.Compression.FileSystem
$fullZip = Join-Path $dist "ScumMap-$version-full.zip"
$updateZip = Join-Path $dist "ScumMap-$version-update.zip"
foreach ($zip in $fullZip, $updateZip) { if (Test-Path $zip) { Remove-Item $zip -Force } }

# Full package: one "ScumMap" folder inside the zip.
[IO.Compression.ZipFile]::CreateFromDirectory($app, $fullZip, 'Optimal', $true)

# Update package: files at the zip root, and no tiles (they are large and do not change).
Copy-Item $app $updateStage -Recurse
foreach ($heavy in 'tiles', 'map.jpg') {
    $path = Join-Path $updateStage $heavy
    if (Test-Path $path) { Remove-Item $path -Recurse -Force }
}
[IO.Compression.ZipFile]::CreateFromDirectory($updateStage, $updateZip, 'Optimal', $false)
Remove-Item $updateStage -Recurse -Force

$hash = (Get-FileHash $updateZip -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content "$updateZip.sha256" "$hash  $(Split-Path $updateZip -Leaf)" -Encoding ascii

Get-Item $fullZip, $updateZip | ForEach-Object { '{0}  {1:N1} MB' -f $_.Name, ($_.Length / 1MB) }

if ($Release) {
    if (-not $repo) { throw 'No <UpdateRepo> in ScumMap.csproj.' }
    gh release create "v$version" $fullZip $updateZip "$updateZip.sha256" --repo $repo --title "SCUM Map $version" --generate-notes
    if ($LASTEXITCODE -ne 0) { throw 'gh release create failed.' }
}
