#requires -Version 5.1
[CmdletBinding()]
param([switch]$FrameworkDependent)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dist = Join-Path $root 'dist'
$name = if ($FrameworkDependent) { 'SoundTrace-win-x64-dependent' } else { 'SoundTrace-win-x64' }
$final = Join-Path $dist $name
$zip = "$final.zip"
if ((Test-Path -LiteralPath $final) -and -not (Test-Path -LiteralPath (Join-Path $final 'SoundTrace-package.txt'))) {
    throw "Build directory already exists and is not a SoundTrace package: $final"
}

$stage = Join-Path $dist ("stage-" + [Guid]::NewGuid().ToString('N'))
$tempZip = "$stage.zip"
New-Item -ItemType Directory -Path $stage -Force | Out-Null
try {
    $app = Join-Path $stage 'app'
    $project = Join-Path $root 'src/SoundTrace/SoundTrace.csproj'
    $selfContained = if ($FrameworkDependent) { 'false' } else { 'true' }
    & dotnet publish $project -c Release -r win-x64 --self-contained $selfContained -o $app '-p:EnableWindowsTargeting=true' '-p:DebugType=None' '-p:DebugSymbols=false'
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath (Join-Path $app 'SoundTrace.exe'))) {
        throw "dotnet publish failed (exit $LASTEXITCODE). Install the .NET 8 SDK and check the preceding error."
    }
    $extensionDir = New-Item -ItemType Directory -Path (Join-Path $stage 'extensions')
    foreach ($browser in 'chromium', 'firefox') {
        $source = Join-Path $root "extensions/$browser"
        if (-not (Test-Path -LiteralPath (Join-Path $source 'manifest.json'))) { throw "Missing extension: $source" }
        Copy-Item -LiteralPath $source -Destination $extensionDir.FullName -Recurse
    }
    $manual = New-Item -ItemType Directory -Path (Join-Path $stage 'manual-test')
    Copy-Item -LiteralPath (Join-Path $root 'extensions/tests/tone.html') -Destination $manual.FullName
    foreach ($file in 'Install.cmd', 'Install.ps1', 'Uninstall.ps1', 'Setup.Common.ps1') {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination $stage
    }
    Copy-Item -LiteralPath (Join-Path $root 'README.md') -Destination $stage
    $prerequisite = if ($FrameworkDependent) { '.NET 8 Desktop Runtime x64 required' } else { 'Runtime included' }
    [IO.File]::WriteAllText((Join-Path $stage 'SoundTrace-package.txt'), "Windows 11 x64 | $prerequisite")
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($stage, $tempZip, [IO.Compression.CompressionLevel]::Optimal, $false)
    if (Test-Path -LiteralPath $final) { Remove-Item -LiteralPath $final -Force -Recurse }
    Move-Item -LiteralPath $stage -Destination $final
    Move-Item -LiteralPath $tempZip -Destination $zip -Force
    Write-Host "Built $zip"
}
finally {
    if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
    if (Test-Path -LiteralPath $tempZip) { Remove-Item -LiteralPath $tempZip -Force }
}
