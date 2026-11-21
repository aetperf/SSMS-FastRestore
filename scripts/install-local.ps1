<#
.SYNOPSIS
  Installs (or removes) the locally built, unsigned SSMS FastRestore VSIX into SSMS 22.
.DESCRIPTION
  Uses the VSIXInstaller.exe of SSMS 22, on the SSMS instance only (not Visual Studio). SSMS must be closed.
  Installer logs: %TEMP%\dd_VSIXInstaller_*.log
.EXAMPLE
  .\scripts\install-local.ps1
  .\scripts\install-local.ps1 -Uninstall
#>
param(
    [string] $Vsix = (Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts\FastRestore.Vsix.vsix'),
    [switch] $Uninstall
)
$ErrorActionPreference = 'Stop'
$extensionId = 'FastRestore.4e7ba7c9-3a49-4610-9a4b-bd625332289c'

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$ssms = & $vswhere -products Microsoft.VisualStudio.Product.Ssms -version '[22.0,23.0)' -format json | ConvertFrom-Json | Select-Object -First 1
if (-not $ssms) { throw 'SSMS 22 not found.' }
$installer = Join-Path $ssms.installationPath 'Common7\IDE\VSIXInstaller.exe'

if (Get-Process -Name Ssms -ErrorAction SilentlyContinue) { throw 'Close SSMS before installing or removing the extension.' }

function Invoke-VsixInstaller([string[]] $Arguments) {
    (Start-Process -FilePath $installer -ArgumentList (@('/quiet', "/instanceIds:$($ssms.instanceId)") + $Arguments) -Wait -PassThru).ExitCode
}

# Remove the installed copy first: during development the version does not change between builds.
$code = Invoke-VsixInstaller @("/u:$extensionId")
if ($code -notin 0, 2003) { throw "VSIXInstaller (uninstall) exit code ${code}: see %TEMP%\dd_VSIXInstaller_*.log" }
if ($Uninstall) {
    Write-Host $(if ($code -eq 0) { "Removed from SSMS $($ssms.installationVersion)." } else { 'Not installed.' })
    return
}

if (-not (Test-Path $Vsix)) { throw "VSIX not found: $Vsix (run scripts\build.ps1 first)." }
$code = Invoke-VsixInstaller @((Resolve-Path $Vsix).Path)
if ($code -ne 0) { throw "VSIXInstaller exit code ${code}: see %TEMP%\dd_VSIXInstaller_*.log" }
Write-Host "Installed into SSMS $($ssms.installationVersion)."
