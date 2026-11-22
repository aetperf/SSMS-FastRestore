<#
.SYNOPSIS
  Opens the FastRestore windows outside SSMS with a simulated backend, in a light and a dark palette.
.DESCRIPTION
  Walks every step of both wizards (database and table), fails on any exception or broken behaviour, and saves a PNG
  of each step in artifacts\ui-smoke. Needs a desktop session (windows briefly open).
#>
param([string] $Output = (Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts\ui-smoke'))
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$msbuild = & $vswhere -latest -products * -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\amd64\MSBuild.exe' | Select-Object -First 1
& $msbuild (Join-Path $root 'tests\FastRestore.UI.Smoke\FastRestore.UI.Smoke.csproj') -restore -nologo -v:minimal -p:Configuration=Debug
if ($LASTEXITCODE -ne 0) { throw "Build failed ($LASTEXITCODE)." }

$exe = Join-Path $root 'tests\FastRestore.UI.Smoke\bin\Debug\net472\FastRestore.UI.Smoke.exe'
New-Item -ItemType Directory -Force $Output | Out-Null
$failed = $false
foreach ($theme in 'light', 'dark') {
    $process = Start-Process -FilePath $exe -ArgumentList @("`"$Output`"", $theme) -Wait -PassThru
    $result = Get-Content (Join-Path $Output "result-$theme.txt") -Raw
    Write-Host "[$theme] exit $($process.ExitCode): $result"
    if ($process.ExitCode -ne 0) { $failed = $true }
}
Write-Host "Screenshots: $Output"
if ($failed) { exit 1 }
