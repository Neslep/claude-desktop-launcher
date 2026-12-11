<#
.SYNOPSIS
    Tests and publishes Claude Launcher to <repo>\dist\ClaudeLauncher.exe.
.DESCRIPTION
    Runs the xUnit tests in launcher\ClaudeLauncher.sln (Release), then publishes the
    WPF app as a framework-dependent single-file win-x64 exe into <repo>\dist.
    Stops if the tests fail. Needs the .NET SDK; no admin rights required.
.PARAMETER SkipTests
    Publish without running the tests first.
.EXAMPLE
    powershell -NoProfile -File launcher\Build-Launcher.ps1
#>
[CmdletBinding()]
param(
    [switch]$SkipTests
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$sln      = Join-Path $PSScriptRoot 'ClaudeLauncher.sln'
$project  = Join-Path $PSScriptRoot 'src\ClaudeLauncher'
$dist     = Join-Path $repoRoot 'dist'

if (-not $SkipTests) {
    & dotnet test $sln -c Release
    if ($LASTEXITCODE -ne 0) { throw "Tests failed (exit $LASTEXITCODE); not publishing." }
}

& dotnet publish $project -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o $dist
if ($LASTEXITCODE -ne 0) { throw "Publish failed (exit $LASTEXITCODE)." }

$exe = Join-Path $dist 'ClaudeLauncher.exe'
if (-not (Test-Path $exe)) { throw "Expected output not found: $exe" }
Write-Host "Built: $exe"
