<#
.SYNOPSIS
  Restores real tables through the extension's backend, outside SSMS, and saves a PNG of each step.
.DESCRIPTION
  Opens the FastRestore windows with RestoreBackend (compiled from the VSIX sources) against a live instance: msdb,
  FastRestore.Engine and FastTransfer. Restores five AdventureWorks tables with the suffix _live_{yyyyMMdd}, overwriting
  the ones restored by an earlier run, then Production.Product with the table wizard. Only on a test instance.
  Results in artifacts\ui-live: result-live.txt, restored.txt, output-pane.txt and the screenshots.
.EXAMPLE
  .\scripts\ui-live.ps1 -FastTransfer D:\AETP\Git\FastTransfer\bin\publish\win-x64\FastTransfer.exe -License D:\FastTransfer\latest\FastTransfer.lic
#>
param(
    [Parameter(Mandatory)] [string] $FastTransfer,
    [Parameter(Mandatory)] [string] $License,
    [string] $Server = 'localhost\SS2025',
    [string] $Database = 'AdventureWorks2025',
    [string] $CatalogDriver = '',
    [ValidateSet('light', 'dark')] [string[]] $Theme = @('light'),
    [string] $Output = (Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts\ui-live')
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$msbuild = & $vswhere -latest -products * -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\amd64\MSBuild.exe' | Select-Object -First 1
& $msbuild (Join-Path $root 'tests\FastRestore.UI.Live\FastRestore.UI.Live.csproj') -restore -nologo -v:minimal -p:Configuration=Debug
if ($LASTEXITCODE -ne 0) { throw "Build failed ($LASTEXITCODE)." }

$exe = Join-Path $root 'tests\FastRestore.UI.Live\bin\Debug\net472\FastRestore.UI.Live.exe'
New-Item -ItemType Directory -Force $Output | Out-Null
$failed = $false
foreach ($t in $Theme) {
    $arguments = @("`"$Output`"", $t, $Server, $Database, "`"$FastTransfer`"", "`"$License`"")
    if ($CatalogDriver) { $arguments += "`"$CatalogDriver`"" }
    $process = Start-Process -FilePath $exe -ArgumentList $arguments -Wait -PassThru
    $result = Get-Content (Join-Path $Output 'result-live.txt') -Raw
    Write-Host "[$t] exit $($process.ExitCode): $result"
    if ($process.ExitCode -ne 0) { $failed = $true }
}
Write-Host "Screenshots: $Output"
if ($failed) { exit 1 }
