[CmdletBinding()]
param(
    [switch]$RemoveData
)

$ErrorActionPreference = 'Stop'

if (Get-Process -Name Feather -ErrorAction SilentlyContinue) {
    throw 'Close Feather APK before uninstalling it.'
}

$installDir = Join-Path $env:LOCALAPPDATA 'Programs\FeatherAPK'
$link = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Feather APK.lnk'

$ext = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Software\Classes\.apk', $true)
if ($ext) {
    $current = $ext.GetValue($null)
    if ($current -eq 'FeatherAPK.apk') { $ext.DeleteValue($null, $false) }
    $ext.Dispose()
}
try { [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKeyTree('Software\Classes\FeatherAPK.apk', $false) } catch { }

if (Test-Path -LiteralPath $link) { Remove-Item -LiteralPath $link -Force }
if (Test-Path -LiteralPath $installDir) { Remove-Item -LiteralPath $installDir -Recurse -Force }

if ($RemoveData) {
    foreach ($dir in @((Join-Path $env:APPDATA 'FeatherAPK'), (Join-Path $env:LOCALAPPDATA 'FeatherAPK'))) {
        if (Test-Path -LiteralPath $dir) { Remove-Item -LiteralPath $dir -Recurse -Force }
    }
    Write-Host 'Settings, logs, and the downloaded display component were removed.'
} else {
    Write-Host 'Settings, logs, and the downloaded display component were kept.'
    Write-Host 'Pass -RemoveData to delete them too.'
}

Write-Host 'Feather APK was uninstalled. Your Android SDK, AVDs, and installed Android apps were left untouched.'
