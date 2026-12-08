# Shared by the current-user Windows installer and uninstaller (PowerShell 5.1+).
Set-StrictMode -Version 2.0
if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) { throw '安装和卸载脚本需要在 Windows 上运行。' }

$installRoot = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'SoundTrace'
$installedExe = Join-Path $installRoot 'app\SoundTrace.exe'
$markerName = 'soundtrace-install.json'
$packageId = 'SoundTrace-install-f03497a8-7985-4c5d-9584-72ebd31b45aa'
$hostName = 'com.soundtrace.bridge'
$extensionId = 'deijcjkkdeembbbcifbngpeapglmchdc'
$firefoxId = 'soundtrace@local.invalid'

function Enter-SetupLock {
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $mutex = New-Object Threading.Mutex($false, "Local\SoundTrace.Setup.$sid")
    try { $locked = $mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $locked = $true }
    if (-not $locked) { $mutex.Dispose(); throw '另一个 SoundTrace 安装或卸载任务正在运行。' }
    return $mutex
}

# A manifest entry is always a file below the install root. Refuse junctions
# or rooted/traversal entries even if the on-disk inventory has changed.
function Get-InstallFile([string]$relative) {
    if ([string]::IsNullOrWhiteSpace($relative) -or [IO.Path]::IsPathRooted($relative) -or
        $relative -match '(^|[\\/])\.\.?([\\/]|$)|[:*?"<>|]') { throw "安装清单中的相对路径无效：$relative" }
    $path = [IO.Path]::GetFullPath((Join-Path $installRoot $relative))
    if (-not $path.StartsWith("$installRoot\", [StringComparison]::OrdinalIgnoreCase)) { throw "安装清单中的相对路径无效：$relative" }
    $item = $path
    while ($item.Length -ge $installRoot.Length) {
        if ((Test-Path -LiteralPath $item) -and ((Get-Item -LiteralPath $item -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "安装路径包含重解析点：$item"
        }
        $item = [IO.Path]::GetDirectoryName($item)
    }
    return $path
}

function Get-InstalledState {
    $path = Get-InstallFile $markerName
    if (-not [IO.File]::Exists($path)) { return }
    $state = [IO.File]::ReadAllText($path) | ConvertFrom-Json
    if ($state.package -ne $packageId -or -not $state.files) { throw "不能识别此安装清单：$path" }
    foreach ($file in $state.files) { $null = Get-InstallFile $file }
    return $state
}

function Get-Registrations {
    $chromium = Join-Path $installRoot 'native\chromium.json'
    $firefox = Join-Path $installRoot 'native\firefox.json'
    # Chromium forks can consult Google's or Chromium's key. Comet's own
    # vendor path is a compatibility attempt and may vary across releases.
    foreach ($vendor in 'Google\Chrome','Chromium','Microsoft\Edge','Perplexity\Comet','Mozilla') {
        $manifest = if ($vendor -eq 'Mozilla') { $firefox } else { $chromium }
        [pscustomobject]@{ Key = "Software\$vendor\NativeMessagingHosts\$hostName"; Name = ''; Expected = $manifest }
    }
    [pscustomobject]@{ Key = 'Software\Microsoft\Windows\CurrentVersion\Run'; Name = 'SoundTrace'; Expected = ('"' + $installedExe + '"') }
}

function Read-Registration($entry) {
    $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($entry.Key)
    if ($null -eq $key) { return }
    try { return $key.GetValue($entry.Name, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames) }
    finally { $key.Dispose() }
}

function Write-Registration($entry) {
    $key = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey($entry.Key)
    try {
        $old = $key.GetValue($entry.Name, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
        if ($null -ne $old -and $old -ne $entry.Expected) { throw "注册项已由其他安装使用：HKCU\$($entry.Key)" }
        $key.SetValue($entry.Name, $entry.Expected, [Microsoft.Win32.RegistryValueKind]::String)
    }
    finally { $key.Dispose() }
}

function Remove-Registration($entry) {
    $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($entry.Key, $true)
    if ($null -eq $key) { return }
    try {
        if ($key.GetValue($entry.Name, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames) -ne $entry.Expected) { return }
        $key.DeleteValue($entry.Name, $false)
        $removeKey = $entry.Name -eq '' -and $key.ValueCount -eq 0 -and $key.SubKeyCount -eq 0
    }
    finally { $key.Dispose() }
    if ($removeKey) { [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKey($entry.Key, $false) }
}

function Stop-InstalledProcesses {
    foreach ($process in @(Get-Process -Name SoundTrace -ErrorAction SilentlyContinue)) {
        try {
            if ($process.Path -ieq $installedExe) {
                $process.Kill()
                if (-not $process.WaitForExit(5000)) { throw "未能停止 $installedExe" }
            }
        }
        catch [System.InvalidOperationException] { if (-not $process.HasExited) { throw } }
        finally { $process.Dispose() }
    }
}

function Remove-EmptyDirectories([string[]]$files) {
    $dirs = foreach ($file in $files) {
        $dir = [IO.Path]::GetDirectoryName((Get-InstallFile $file))
        while ($dir -ne $installRoot) {
            $dir
            $dir = [IO.Path]::GetDirectoryName($dir)
        }
    }
    foreach ($dir in @($dirs | Sort-Object -Unique -Descending)) {
        if ([IO.Directory]::Exists($dir) -and [IO.Directory]::GetFileSystemEntries($dir).Count -eq 0) { [IO.Directory]::Delete($dir) }
    }
}
