<#
.SYNOPSIS
  Installs (or removes) the locally built, unsigned SSMS FastRestore into SSMS 20.
.DESCRIPTION
  SSMS 20 (Visual Studio 2017 isolated shell) has no VSIXInstaller for extensions: the extension is the folder
  Common7\IDE\Extensions\FastRestore, whose FastRestore.Vsix.pkgdef the shell finds at start-up. The script copies
  artifacts\ssms20\FastRestore there (built by scripts\build.ps1) and touches extensions.configurationchanged so that
  SSMS rebuilds its configuration. Program Files needs administrator rights: the script asks for them (UAC) when it
  does not have them. SSMS 20 must be closed.
.EXAMPLE
  .\scripts\install-ssms20.ps1
  .\scripts\install-ssms20.ps1 -Uninstall
#>
param(
    [string] $Source = (Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts\ssms20\FastRestore'),
    [string] $Ssms = 'C:\Program Files (x86)\Microsoft SQL Server Management Studio 20',
    [switch] $Uninstall
)
$ErrorActionPreference = 'Stop'

$ide = Join-Path $Ssms 'Common7\IDE'
if (-not (Test-Path (Join-Path $ide 'Ssms.exe'))) { throw "SSMS 20 not found: $Ssms" }
$target = Join-Path $ide 'Extensions\FastRestore'

$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) {
    # Same script, elevated; its window stays open on an error so that it can be read.
    $arguments = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-Command',
        "& { try { & '$PSCommandPath' -Source '$Source' -Ssms '$Ssms' $(if ($Uninstall) { '-Uninstall' }) } catch { Write-Host `$_ -ForegroundColor Red; Read-Host 'Press Enter' ; exit 1 } }")
    $shell = if (Get-Command pwsh -ErrorAction SilentlyContinue) { 'pwsh' } else { 'powershell' }
    $process = Start-Process $shell -ArgumentList $arguments -Verb RunAs -Wait -PassThru
    if ($process.ExitCode -ne 0) { throw "The elevated install failed ($($process.ExitCode))." }
    Write-Host $(if ($Uninstall) { "Removed from $ide." } else { "Installed into $target." })
    return
}

$running = Get-Process -Name Ssms -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($ide, [StringComparison]::OrdinalIgnoreCase) }
if ($running) { throw 'Close SSMS 20 before installing or removing the extension.' }

if (Test-Path $target) { Remove-Item $target -Recurse -Force }
if (-not $Uninstall) {
    if (-not (Test-Path (Join-Path $Source 'FastRestore.Vsix.pkgdef'))) { throw "Not built: $Source (run scripts\build.ps1 first)." }
    Copy-Item $Source $target -Recurse
}

# The shell rebuilds its pkgdef configuration when this file is newer than its cache.
$marker = Join-Path $ide 'Extensions\extensions.configurationchanged'
if (Test-Path $marker) { (Get-Item $marker).LastWriteTime = Get-Date } else { New-Item -ItemType File $marker | Out-Null }
Write-Host $(if ($Uninstall) { "Removed from $ide." } else { "Installed into $target." })
