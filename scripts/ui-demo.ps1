<#
.SYNOPSIS
  Records the three videos of the README (animated GIFs) and takes its screenshots, on a live test instance.

.DESCRIPTION
  Runs tests\FastRestore.UI.Live in --demo mode: the FastRestore windows, outside SSMS, with the extension's real
  backend against tpch_100 (SSMS 22 light theme). The windows are driven as a user would, with a very large pointer:
  - database-restore.gif: nation, region and part from the last differential, into the schema restore, part as a
    clustered columnstore; the backup files unfolded with the menu button, then folded. With SSMS 22 running and its
    Object Explorer connected to the instance (Databases expanded), it starts and ends there, real mouse and keyboard
    input (do not touch them, about three minutes): the tables of tpch_100 before, a right-click on tpch_100 with a
    zoom on the context menu and its FastRestore entry, the window where SSMS opens it; after it, Tables refreshed
    (the restored tables appear), Select Top 1000 Rows of the restored part, its columns replaced by COUNT(*) and run
    again, then the Disk Usage by Top Tables report. The query window shows the Windows login (demo data);
  - table-restore.gif: dbo.supplier from the last differential, into the schema restore. With SSMS 22 running and
    its Object Explorer connected to the instance, it starts there: tpch_100 and Tables expanded, a right-click on
    the table, the FastRestore entry (real mouse input: do not touch the mouse); the wizard then opens where SSMS
    opens it, run by the harness (its FastTransfer output carries no personal data);
  - backupset-restore.gif: the 7 files of C:\MSBAKTEST\NOCOMPRESS (tpch_100, a full in 6 stripes and a differential)
    added in the Windows file dialog (its navigation pane, which shows the user's folders, is painted over; the folder
    is opened off camera), the last differential, nation, region and customer into the schema restore. With SSMS 22
    running and its Object Explorer connected, it starts there: a right-click on Databases, the FastRestore Tables
    from BackupSet... entry (real mouse input: do not touch the mouse or the keyboard).
  - logs-restore.gif, with -Only logs alone (not part of a run without -Only): "Apply log backups" in the table
    assistant, on the database sales that scripts\ui-demo-logs-db.ps1 builds (a full backup, a log backup every few
    minutes, most of dbo.orders deleted by mistake in between). The box is ticked, the last log backup before the
    mistake is chosen and dbo.orders is restored as it was then into the schema restore. With SSMS 22 running and its
    Object Explorer connected (sales in view under Databases), it starts there as the table video does (real mouse
    input: do not touch the mouse); without SSMS, the window alone is filmed.
  - menu-table.png, menu-database.png, menu-databases-folder.png, with -Only menus alone: the context menu of Object
    Explorer with its FastRestore entry, from a table (sales.dbo.orders), a database (sales) and the Databases folder.
    SSMS 22 running and connected, the database sales there (scripts\ui-demo-logs-db.ps1); real mouse input.
  The windows stay on top while recording (about two minutes): do not cover them. The tables of an earlier take are
  dropped first, only if FastRestore created them. The FastTransfer output shown carries no personal data.
  The GIFs, made lighter (--shrink: fewer frames during the camera moves; the recordings stay in the output folder
  as *.full.gif), and the screenshots are copied into docs\images.

.EXAMPLE
  .\scripts\ui-demo.ps1 -FastTransfer D:\FastTransfer\preview\FastTransfer.exe -License D:\FastTransfer\latest\FastTransfer.lic
  .\scripts\ui-demo.ps1 -FastTransfer D:\FastTransfer\latest\FastTransfer.exe -License D:\FastTransfer\latest\FastTransfer.lic -Only files
  .\scripts\ui-demo-logs-db.ps1; .\scripts\ui-demo.ps1 -FastTransfer D:\FastTransfer\latest\FastTransfer.exe -License D:\FastTransfer\latest\FastTransfer.lic -Only logs
#>
param(
    [Parameter(Mandatory)] [string] $FastTransfer,
    [Parameter(Mandatory)] [string] $License,
    [string] $Server = 'localhost\SS2025',
    [ValidateSet('', 'database', 'table', 'files', 'logs', 'menus')] [string] $Only = '',
    [string] $Output = (Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts\ui-demo')
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$msbuild = & $vswhere -latest -products * -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\amd64\MSBuild.exe' | Select-Object -First 1
& $msbuild (Join-Path $root 'tests\FastRestore.UI.Live\FastRestore.UI.Live.csproj') -restore -nologo -v:minimal -p:Configuration=Debug
if ($LASTEXITCODE -ne 0) { throw "Build failed ($LASTEXITCODE)." }

$exe = Join-Path $root 'tests\FastRestore.UI.Live\bin\Debug\net472\FastRestore.UI.Live.exe'
if (Test-Path $Output) { Remove-Item (Join-Path $Output '*') -Include *.gif, *.png, result-demo.txt -Force }
New-Item -ItemType Directory -Force $Output | Out-Null
$arguments = @('--demo', "`"$Output`"", $Server, "`"$FastTransfer`"", "`"$License`"")
if ($Only) { $arguments += $Only }
$process = Start-Process -FilePath $exe -ArgumentList $arguments -Wait -PassThru
$result = Get-Content (Join-Path $Output 'result-demo.txt') -Raw
Write-Host "exit $($process.ExitCode): $result"
if ($process.ExitCode -ne 0) { exit 1 }

# Lighter videos for the README (camera moves at fewer frames a second: 11 MB down to 5 MB for the database video).
foreach ($gif in Get-ChildItem $Output -Filter '*.gif' | Where-Object Name -notlike '*.full.gif') {
    $full = Join-Path $Output ($gif.BaseName + '.full.gif')
    Move-Item $gif.FullName $full -Force
    $shrink = Start-Process -FilePath $exe -ArgumentList @('--shrink', "`"$full`"", "`"$($gif.FullName)`"", 1200, 3) -Wait -PassThru
    if ($shrink.ExitCode -ne 0 -or -not (Test-Path $gif.FullName)) { throw "Shrinking $($gif.Name) failed ($($shrink.ExitCode))." }
}

# Into the README: the videos, the screenshots without the theme suffix.
$images = Join-Path $root 'docs\images'
New-Item -ItemType Directory -Force $images | Out-Null
Get-ChildItem $Output -Filter '*.gif' | Where-Object Name -notlike '*.full.gif' | Copy-Item -Destination $images -Force
Get-ChildItem $Output -Filter '*-light.png' | ForEach-Object { Copy-Item $_.FullName (Join-Path $images ($_.Name -replace '-light\.png$', '.png')) -Force }
Get-ChildItem $images -Include *.gif, *.png -Recurse | Sort-Object Name | Format-Table Name, @{ n = 'KB'; e = { [int]($_.Length / 1KB) } } -AutoSize
