[CmdletBinding()]
param(
    [switch]$Associate,
    [switch]$NoShortcut
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$source = Join-Path $root 'dist\Feather\Feather.exe'

if (-not (Test-Path -LiteralPath $source)) {
    Write-Host 'Feather.exe is not published yet; publishing now...'
    & (Join-Path $PSScriptRoot 'publish.ps1')
    if (-not (Test-Path -LiteralPath $source)) { throw 'Publish failed; no Feather.exe was produced.' }
}

if (Get-Process -Name Feather -ErrorAction SilentlyContinue) {
    throw 'Close Feather APK before installing or updating it.'
}

$installDir = Join-Path $env:LOCALAPPDATA 'Programs\FeatherAPK'
New-Item -ItemType Directory -Force -Path $installDir | Out-Null
$exe = Join-Path $installDir 'Feather.exe'
Copy-Item -LiteralPath $source -Destination $exe -Force

$uninstaller = Join-Path $root 'dist\Feather\uninstall.ps1'
if (Test-Path -LiteralPath $uninstaller) {
    Copy-Item -LiteralPath $uninstaller -Destination (Join-Path $installDir 'uninstall.ps1') -Force
}

if (-not $NoShortcut) {
    $programs = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs'
    New-Item -ItemType Directory -Force -Path $programs | Out-Null
    $link = Join-Path $programs 'Feather APK.lnk'
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $shell.CreateShortcut($link)
    $shortcut.TargetPath = $exe
    $shortcut.WorkingDirectory = $installDir
    $shortcut.IconLocation = "$exe,0"
    $shortcut.Description = 'Run Android APKs with Feather APK'
    $shortcut.Save()
    Write-Host "Shortcut: $link"
}

if ($Associate) {
    $ext = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey('Software\Classes\.apk')
    $previous = $ext.GetValue($null)
    if ($previous -and $previous -ne 'FeatherAPK.apk') {
        Write-Warning "Replacing the existing .apk handler '$previous' for this user."
    }
$ext.SetValue($null, 'FeatherAPK.apk')

    $prog = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey('Software\Classes\FeatherAPK.apk')
    $prog.SetValue($null, 'Android application package')
    $prog.SetValue('FriendlyTypeName', 'Android application package')
    [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey('Software\Classes\FeatherAPK.apk\DefaultIcon').SetValue($null, '"' + $exe + '",0')
    [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey('Software\Classes\FeatherAPK.apk\shell\open\command').SetValue($null, '"' + $exe + '" --open "%1"')

    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class FeatherShellNotify
{
    [DllImport("shell32.dll")]
    public static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
}
'@
    [FeatherShellNotify]::SHChangeNotify(0x08000000, 0, [IntPtr]::Zero, [IntPtr]::Zero)
    Write-Host 'Registered .apk with Feather APK for the current user.'
}

Write-Host "Installed Feather APK to $installDir"
