#requires -Version 5.1
[CmdletBinding()]
param([switch]$NoStart)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Setup.Common.ps1')
$payload = $PSScriptRoot
if (-not (Test-Path -LiteralPath (Join-Path $payload 'app\SoundTrace.exe'))) {
    throw '请从解压后的运行包中启动 Install.cmd。若使用源码，请先运行 scripts\Build.ps1。'
}
if (-not [Environment]::Is64BitOperatingSystem) { throw '此运行包需要能运行 x64 应用的 Windows 系统。' }

$mutex = Enter-SetupLock
$temp = Join-Path (Split-Path $installRoot -Parent) ("SoundTrace-setup-" + [Guid]::NewGuid().ToString('N'))
$stage = Join-Path $temp 'new'
$backup = Join-Path $temp 'previous'
$keepBackup = $false
try {
    $previous = Get-InstalledState
    $oldFiles = @()
    if ($null -ne $previous) { $oldFiles = @($previous.files) + $markerName }
    elseif (Test-Path -LiteralPath $installRoot) {
        if (@(Get-ChildItem -LiteralPath $installRoot -Force).Count -gt 0) { throw "安装目录中已有其他文件：$installRoot" }
    }

    $entries = @(Get-Registrations)
    $original = @{}
    foreach ($entry in $entries) {
        $saved = Read-Registration $entry
        if ($null -ne $saved -and $saved -ne $entry.Expected) { throw "注册项已被其他程序占用：HKCU\$($entry.Key) $($entry.Name)" }
        $original[$entry.Key] = $saved
    }

    [IO.Directory]::CreateDirectory($stage) | Out-Null
    foreach ($item in 'app','extensions','README.md','Uninstall.ps1','Setup.Common.ps1') {
        Copy-Item -LiteralPath (Join-Path $payload $item) -Destination $stage -Recurse
    }
    $native = [IO.Directory]::CreateDirectory((Join-Path $stage 'native')).FullName
    $utf8 = New-Object Text.UTF8Encoding($false)
    foreach ($browser in 'chromium','firefox') {
        $manifest = [ordered]@{ name = $hostName; description = 'SoundTrace tab integration'; path = $installedExe; type = 'stdio' }
        if ($browser -eq 'firefox') { $manifest.allowed_extensions = @($firefoxId) }
        else { $manifest.allowed_origins = @("chrome-extension://$extensionId/") }
        [IO.File]::WriteAllText((Join-Path $native "$browser.json"), ($manifest | ConvertTo-Json), $utf8)
    }
    $newFiles = @(Get-ChildItem -LiteralPath $stage -File -Recurse | ForEach-Object { $_.FullName.Substring($stage.Length + 1) })
    $inventory = [ordered]@{ package = $packageId; files = $newFiles }
    [IO.File]::WriteAllText((Join-Path $stage $markerName), ($inventory | ConvertTo-Json -Depth 3), $utf8)
    $newFiles += $markerName

    foreach ($file in $newFiles) {
        $path = Get-InstallFile $file
        if ((Test-Path -LiteralPath $path) -and $file -notin $oldFiles) { throw "已存在同名文件，安装程序未改动它：$path" }
    }

    # Keep a rollback copy on the same volume. Only files in the inventories
    # are replaced, so additional user files survive upgrades and removals.
    $moved = New-Object 'System.Collections.Generic.List[string]'
    $written = New-Object 'System.Collections.Generic.List[string]'
    try {
        foreach ($entry in $entries) { Remove-Registration $entry }
        if ($null -ne $previous) { Stop-InstalledProcesses }
        foreach ($file in $oldFiles) {
            $path = Get-InstallFile $file
            if ([IO.File]::Exists($path)) {
                $saved = Join-Path $backup $file
                [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($saved)) | Out-Null
                [IO.File]::Move($path, $saved)
                $moved.Add($file)
            }
        }
        foreach ($file in $newFiles) {
            $path = Get-InstallFile $file
            [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path)) | Out-Null
            [IO.File]::Move((Join-Path $stage $file), $path)
            $written.Add($file)
        }
        foreach ($entry in $entries) {
            # Preserve a previously disabled sign-in option during an update.
            if ($entry.Name -eq 'SoundTrace' -and $null -ne $previous -and $null -eq $original[$entry.Key]) { continue }
            Write-Registration $entry
        }
    }
    catch {
        $failure = $_
        try {
            foreach ($entry in $entries) { Remove-Registration $entry }
            foreach ($file in $written) { [IO.File]::Delete((Get-InstallFile $file)) }
            foreach ($file in $moved) { [IO.File]::Move((Join-Path $backup $file), (Get-InstallFile $file)) }
            foreach ($entry in $entries) { if ($null -ne $original[$entry.Key]) { Write-Registration $entry } }
            Remove-EmptyDirectories $newFiles
        }
        catch { $keepBackup = $true; Write-Warning "回滚遇到问题，旧文件保存在 $backup。$($_.Exception.Message)" }
        throw $failure
    }
    Remove-EmptyDirectories $oldFiles
    Write-Host "SoundTrace 已安装到 $installRoot"
    Write-Host "要显示发声的标签页，请按 README.md 中的步骤为每个浏览器配置扩展。扩展目录为 $installRoot\extensions"
    if (-not $NoStart) { Start-Process -FilePath $installedExe }
}
finally {
    if (-not $keepBackup -and (Test-Path -LiteralPath $temp)) { Remove-Item -LiteralPath $temp -Recurse -Force }
    $mutex.ReleaseMutex()
    $mutex.Dispose()
}
