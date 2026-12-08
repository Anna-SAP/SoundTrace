#requires -Version 5.1
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Setup.Common.ps1')
$mutex = Enter-SetupLock
try {
    $state = Get-InstalledState
    if ($null -eq $state) { Write-Host '当前用户尚未安装 SoundTrace。'; return }
    foreach ($entry in @(Get-Registrations)) { Remove-Registration $entry }
    Stop-InstalledProcesses
    $files = @($state.files)
    foreach ($file in $files) { [IO.File]::Delete((Get-InstallFile $file)) }
    Remove-EmptyDirectories $files
    [IO.File]::Delete((Get-InstallFile $markerName))
    if ([IO.Directory]::GetFileSystemEntries($installRoot).Count -eq 0) { [IO.Directory]::Delete($installRoot) }
    Write-Host '已卸载 SoundTrace。请在每个安装过扩展的浏览器配置中移除 SoundTrace 扩展。'
}
finally {
    $mutex.ReleaseMutex()
    $mutex.Dispose()
}
