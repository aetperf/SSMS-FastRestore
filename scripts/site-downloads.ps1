<#
.SYNOPSIS
  Puts the files of the latest final release on the site, with their size and SHA-256 (the Pages workflow runs it).
.DESCRIPTION
  Downloads FastRestore-<version>.vsix, FastRestore-ssms20-<version>.zip and SHA256SUMS of the latest release that is
  not a preview (gh, GH_TOKEN: the repository can be private, the site is public) into <Site>\download, checks each
  file against SHA256SUMS and against -MaxBytes (10 MB: GitHub Pages is not meant for large files), then fills the
  placeholders of the site's HTML pages:
    @VERSION@, @VSIX@, @VSIX_SIZE@, @VSIX_SHA256@, @ZIP@, @ZIP_SIZE@, @ZIP_SHA256@.
  Fails, and the site is not deployed, when a file is missing, too large, does not match SHA256SUMS, or a placeholder
  is left.
.EXAMPLE
  .\scripts\site-downloads.ps1 -Site _site
  .\scripts\site-downloads.ps1 -Site $env:TEMP\site -Tag v0.3.0
#>
param(
    [Parameter(Mandatory)] [string] $Site,
    # A release tag; by default the latest release that is not a preview.
    [string] $Tag,
    [long] $MaxBytes = 10MB
)
$ErrorActionPreference = 'Stop'

if (-not $Tag) {
    $Tag = gh release view --json tagName --jq .tagName
    if ($LASTEXITCODE -ne 0 -or -not $Tag) { throw 'No release found (gh release view).' }
}
$version = $Tag -replace '^v', ''
$files = [ordered]@{ VSIX = "FastRestore-$version.vsix"; ZIP = "FastRestore-ssms20-$version.zip" }

$download = Join-Path $Site 'download'
New-Item -ItemType Directory -Force $download | Out-Null
gh release download $Tag --dir $download --clobber --pattern $files.VSIX --pattern $files.ZIP --pattern SHA256SUMS
if ($LASTEXITCODE -ne 0) { throw "gh release download $Tag failed ($LASTEXITCODE)." }

$sums = @{}
foreach ($line in Get-Content (Join-Path $download 'SHA256SUMS')) {
    if ($line -match '^([0-9a-fA-F]{64})\s+\*?(.+)$') { $sums[$Matches[2].Trim()] = $Matches[1].ToLowerInvariant() }
}

function Format-Size([long] $bytes) {
    # Invariant: 1.2 MB on any machine.
    $culture = [Globalization.CultureInfo]::InvariantCulture
    if ($bytes -ge 1MB) { return [string]::Format($culture, '{0:0.0} MB', $bytes / 1MB) }
    return [string]::Format($culture, '{0:0} KB', $bytes / 1KB)
}

$values = @{ VERSION = $version }
foreach ($key in $files.Keys) {
    $name = $files[$key]
    $path = Join-Path $download $name
    if (-not (Test-Path $path)) { throw "$name is not an asset of $Tag." }
    $length = (Get-Item $path).Length
    if ($length -gt $MaxBytes) { throw "$name is $(Format-Size $length), more than $(Format-Size $MaxBytes): it is not put on the site." }
    $hash = (Get-FileHash $path -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($sums[$name] -ne $hash) { throw "$name does not match the SHA256SUMS of $Tag." }
    $values[$key] = $name
    $values["${key}_SIZE"] = Format-Size $length
    $values["${key}_SHA256"] = $hash
    Write-Host "$name  $(Format-Size $length)  $hash"
}

foreach ($page in Get-ChildItem $Site -Filter *.html) {
    $html = [IO.File]::ReadAllText($page.FullName)
    foreach ($key in $values.Keys) { $html = $html.Replace("@$key@", $values[$key]) }
    $left = [regex]::Matches($html, '@[A-Z0-9_]+@') | ForEach-Object Value | Select-Object -Unique
    if ($left) { throw "$($page.Name): placeholders left: $($left -join ', ')" }
    [IO.File]::WriteAllText($page.FullName, $html)
}

Write-Host "Site: FastRestore $version from $Tag in download/."
