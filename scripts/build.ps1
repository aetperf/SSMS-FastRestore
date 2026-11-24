<#
.SYNOPSIS
  Builds SSMS FastRestore (unsigned) and runs the unit tests.
.DESCRIPTION
  The VSIX needs the MSBuild of Visual Studio (or of the VS Build Tools), found with vswhere; SSMS is not needed
  to build. The SSMS contract tests run when SSMS 22 is installed (or FASTRESTORE_SSMS_IDE is set), and are
  skipped otherwise.
  Output: artifacts\FastRestore.Vsix.vsix (SSMS 22; also 21) and artifacts\ssms20\FastRestore (SSMS 20, a folder for
  Common7\IDE\Extensions, installed with scripts\install-ssms20.ps1).
#>
param(
    [ValidateSet('Debug', 'Release')] [string] $Configuration = 'Release',
    [switch] $SkipTests,
    # Extra MSBuild properties, Name=Value (the release workflow sets the version this way).
    [string[]] $MSBuildProperty = @()
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path $vswhere)) { throw "vswhere not found: install Visual Studio or the Visual Studio Build Tools." }
# -requires Microsoft.Component.MSBuild leaves out SSMS, which vswhere also lists and which ships its own MSBuild.
$msbuild = & $vswhere -latest -products * -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\amd64\MSBuild.exe' | Select-Object -First 1
if (-not $msbuild) { throw "MSBuild not found with vswhere." }

# The VS MSBuild builds the VSIX (net472, VSSDK targets) and its project references; the .NET SDK builds and
# runs the net10.0 tests, so neither depends on the other's version.
$extra = $MSBuildProperty | ForEach-Object { "-p:$_" }
& $msbuild (Join-Path $root 'src\FastRestore.Vsix\FastRestore.Vsix.csproj') -restore -m -nologo -v:minimal "-p:Configuration=$Configuration" @extra
if ($LASTEXITCODE -ne 0) { throw "Build failed ($LASTEXITCODE)." }

# SSMS 20: the Visual Studio 2017 shell (SDK 15.9) loads only assemblies built against it; same sources.
& $msbuild (Join-Path $root 'src\FastRestore.Vsix\FastRestore.Vsix.csproj') -restore -m -nologo -v:minimal "-p:Configuration=$Configuration" -p:SsmsTarget=20 @extra
if ($LASTEXITCODE -ne 0) { throw "Build for SSMS 20 failed ($LASTEXITCODE)." }

if (-not $SkipTests) {
    dotnet test (Join-Path $root 'tests\FastRestore.Core.Tests') -c $Configuration --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "Tests failed ($LASTEXITCODE)." }
}

$artifacts = Join-Path $root 'artifacts'
New-Item -ItemType Directory -Force $artifacts | Out-Null
$vsix = Join-Path $root "src\FastRestore.Vsix\bin\$Configuration\net472\FastRestore.Vsix.vsix"
Copy-Item $vsix $artifacts -Force
Write-Host "VSIX: $(Join-Path $artifacts 'FastRestore.Vsix.vsix')"
Write-Host "SSMS 20: $(Join-Path $artifacts 'ssms20\FastRestore')"
