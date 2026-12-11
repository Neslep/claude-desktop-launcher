<#
.SYNOPSIS
    Installs Claude Launcher: copies the built exe and creates the desktop shortcut.
.DESCRIPTION
    Copies <repo>\dist\ClaudeLauncher.exe (built by launcher\Build-Launcher.ps1) to
    %USERPROFILE%\ClaudeProfiles\bin\ClaudeLauncher.exe and creates/overwrites a single
    "Claude Launcher.lnk" shortcut on the Desktop. The shortcut's icon is the application
    icon embedded in the installed exe (stable path, survives Claude updates).

    Safe to re-run (idempotent). If the installed launcher is currently running the script
    stops with a message and does not kill it - quit the launcher (tray icon menu, Exit item) first.
    Never touches Claude Desktop, other shortcuts, or any other file. No admin rights needed.
.PARAMETER SourceExe
    The built exe to install. Default: <repo>\dist\ClaudeLauncher.exe.
.PARAMETER InstallDir
    Where to install. Default: %USERPROFILE%\ClaudeProfiles\bin.
.EXAMPLE
    powershell -NoProfile -File launcher\Install-Launcher.ps1
#>
[CmdletBinding()]
param(
    [string]$SourceExe,
    [string]$InstallDir = (Join-Path $env:USERPROFILE 'ClaudeProfiles\bin')
)

$ErrorActionPreference = 'Stop'

if (-not $SourceExe) {
    $SourceExe = Join-Path (Split-Path -Parent $PSScriptRoot) 'dist\ClaudeLauncher.exe'
}
if (-not (Test-Path -LiteralPath $SourceExe)) {
    Write-Host "Built exe not found: $SourceExe"
    Write-Host "Run launcher\Build-Launcher.ps1 first."
    exit 1
}

# dist\ClaudeLauncher.exe is also the output name of scripts\Build-Exe.ps1 (ps2exe wrapper): make sure it is the WPF launcher.
$product = [Diagnostics.FileVersionInfo]::GetVersionInfo((Resolve-Path -LiteralPath $SourceExe).Path).ProductName
if ($product -ne 'Claude Launcher') {
    Write-Host "$SourceExe is not the WPF launcher (ProductName: '$product')."
    Write-Host 'Run launcher\Build-Launcher.ps1 to build it, then run this script again.'
    exit 1
}

$targetExe = Join-Path $InstallDir 'ClaudeLauncher.exe'

# Refuse to overwrite an exe that is in use (only the launcher installed at $targetExe is considered).
$running = @(Get-Process -Name 'ClaudeLauncher' -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -and ($_.Path -ieq $targetExe) })
if ($running.Count -gt 0) {
    Write-Host "Claude Launcher is running (pid $($running.Id -join ', ')) from $targetExe."
    Write-Host 'Quit it first (tray icon menu, Exit item), then run this script again.'
    exit 2
}

New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null
Copy-Item -LiteralPath $SourceExe -Destination $targetExe -Force
Write-Host "Installed: $targetExe"

$desktop = [Environment]::GetFolderPath('Desktop')
$lnkPath = Join-Path $desktop 'Claude Launcher.lnk'
$shell   = New-Object -ComObject WScript.Shell
$lnk     = $shell.CreateShortcut($lnkPath)
$lnk.TargetPath       = $targetExe
$lnk.WorkingDirectory = $InstallDir
$lnk.IconLocation     = "$targetExe,0"   # icon embedded in the exe (ApplicationIcon)
$lnk.Description      = 'Claude Launcher'
$lnk.Save()
Write-Host "Shortcut:  $lnkPath"
