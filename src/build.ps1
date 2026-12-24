param(
    [string]$GameDir = "D:\SteamLibrary\steamapps\common\Nuclear Option",
    [string]$Configuration = "Release",
    [switch]$Install
)

$ErrorActionPreference = "Stop"

$version = "0.6.1"
$workspace = Split-Path $PSScriptRoot -Parent
$project = Join-Path $PSScriptRoot "NOMansFire.csproj"
$distRoot = Join-Path $workspace "dist"
$packageName = "NOMansFire-$version"
$packageDir = Join-Path $distRoot $packageName
$pluginDir = Join-Path $packageDir "BepInEx\plugins\NOMansFire"

Write-Host "Building NO Mans Fire $version with dotnet build ..."
& dotnet build $project -c $Configuration "-p:GameDir=$GameDir" --nologo -v minimal
if ($LASTEXITCODE -ne 0) {
    throw "Plugin build failed with exit code $LASTEXITCODE."
}

$pluginDll = Join-Path $PSScriptRoot "bin\$Configuration\NOMansFire.dll"
if (-not (Test-Path $pluginDll)) {
    throw "Plugin DLL not found at $pluginDll."
}

if (Test-Path $packageDir) {
    Remove-Item $packageDir -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $pluginDir | Out-Null
Copy-Item $pluginDll (Join-Path $pluginDir "NOMansFire.dll") -Force

$readme = Join-Path $PSScriptRoot "README.md"
if (Test-Path $readme) {
    Copy-Item $readme (Join-Path $packageDir "README.md") -Force
}

if ($Install) {
    $installDir = Join-Path $GameDir "BepInEx\plugins\NOMansFire"
    New-Item -ItemType Directory -Force -Path $installDir | Out-Null
    Copy-Item (Join-Path $pluginDir "NOMansFire.dll") (Join-Path $installDir "NOMansFire.dll") -Force
    Write-Host "Installed NO Mans Fire $version to $installDir"
}

Write-Host ""
Write-Host "Folder: $packageDir"
Write-Host "DLL:    $(Join-Path $pluginDir 'NOMansFire.dll')"
