<#
.SYNOPSIS
  Builds self-contained Windows packages of azMUD: artifacts/windows/azMUD-<version>-win-<arch>.zip.

.DESCRIPTION
  Runs on Windows, and with PowerShell 7 (pwsh) on macOS/Linux too: .NET cross-publishes, including the
  executable's icon (build/icon/azMUD.ico) and version resources.
  The zip holds a folder azMUD-<version>-win-<arch>\ with azMUD.exe and everything it needs; unzip and run.

.EXAMPLE
  pwsh build/package-windows.ps1                 # win-x64 and win-arm64
  pwsh build/package-windows.ps1 -Arch x64 -Version 1.2.3
  pwsh build/package-windows.ps1 -NoTrim         # untrimmed (PublishTrimmed=false)
#>
[CmdletBinding()]
param(
    [ValidateSet('x64', 'arm64')]
    [string[]] $Arch = @('x64', 'arm64'),
    [string] $Version = '',
    [switch] $NoReadyToRun,
    [switch] $NoTrim,
    [string] $Out = ''
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src/AzMud.App/AzMud.App.csproj'
if (-not $Out) { $Out = Join-Path $root 'artifacts/windows' }
New-Item -ItemType Directory -Force -Path $Out | Out-Null

function Invoke-Native([string] $exe, [string[]] $arguments) {
    & $exe @arguments
    if ($LASTEXITCODE -ne 0) { throw "$exe failed with exit code $LASTEXITCODE" }
}

if (-not $Version) {
    # From git tags (MinVer, see Directory.Build.props): 1.2.3 on a tagged commit, else 1.2.4-alpha.0.N.
    $Version = (& dotnet msbuild $project -restore -t:MinVer -getProperty:MinVerVersion -nologo).Trim()
}
$r2r = if ($NoReadyToRun) { 'false' } else { 'true' }
$trim = if ($NoTrim) { 'false' } else { 'true' }
Write-Host "==> azMUD $Version for Windows ($($Arch -join ', '); ReadyToRun=$r2r; trimmed=$trim)"

foreach ($a in $Arch) {
    $rid = "win-$a"
    $name = "azMUD-$Version-win-$a"
    $stage = Join-Path $Out $name
    Write-Host "`n==> dotnet publish $rid"
    if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }
    # Clean intermediates: incremental ReadyToRun would reuse images from a previous trimmed/untrimmed publish.
    $obj = Join-Path $root "src/AzMud.App/obj/Release/net10.0/$rid"
    if (Test-Path $obj) { Remove-Item -Recurse -Force $obj }
    # The version is given, so MinVer has no say in it: it only takes three parts (1.2.3), and a hotfix has four.
    Invoke-Native dotnet @('publish', $project, '-c', 'Release', '-r', $rid, '--self-contained', 'true',
        "-p:Version=$Version", '-p:MinVerSkip=true', "-p:PublishReadyToRun=$r2r", "-p:PublishTrimmed=$trim", '-o', $stage, '-nologo')

    # The app host is named after the assembly; ship it as azMUD.exe (it finds AzMud.App.dll by its embedded name).
    Move-Item -Force (Join-Path $stage 'AzMud.App.exe') (Join-Path $stage 'azMUD.exe')
    # SkiaSharp and HarfBuzzSharp ship their native PDBs (about 105 MB); users don't need them.
    Get-ChildItem $stage -Filter '*.pdb' | Where-Object { $_.Name -notlike 'AzMud.*' } | Remove-Item -Force

    $missing = @('lua54.dll', 'libSkiaSharp.dll', 'libHarfBuzzSharp.dll', 'e_sqlite3.dll', 'coreclr.dll', 'hostfxr.dll',
        'AzMud.App.dll') | Where-Object { -not (Test-Path (Join-Path $stage $_)) }
    if ($missing) { throw "missing from ${rid}: $($missing -join ', ')" }
    Write-Host "  native libraries OK: lua54.dll libSkiaSharp.dll libHarfBuzzSharp.dll e_sqlite3.dll coreclr.dll"

    $zip = Join-Path $Out "$name.zip"
    if (Test-Path $zip) { Remove-Item -Force $zip }
    Write-Host "==> Creating $name.zip"
    Compress-Archive -Path $stage -DestinationPath $zip -CompressionLevel Optimal
}

Write-Host "`n==> Done"
Get-ChildItem (Join-Path $Out "azMUD-$Version-win-*.zip") | ForEach-Object {
    '  {0,6:N1} MB  {1}' -f ($_.Length / 1MB), $_.FullName
}
