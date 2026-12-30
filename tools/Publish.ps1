<#
  Publish.ps1 - builds W11DI in Release and puts what a new machine needs in one folder:
    W11DI.exe, W11DI-Gui.exe (the window), their .config files, 7z.exe and 7z.dll (a fresh Windows has no 7-Zip when the drivers go in).
  Default target: <repo>\dist. W11PPI picks it up from its Deploy\W11DI folder (copy dist there before building the stick),
  or give -Target <W11PPI folder>\Deploy\W11DI to publish straight into it.
  W11DI is GPL-3.0: LICENSE goes along as W11DI-License.txt.
  7-Zip is LGPL (7z.dll) and free to redistribute; its license file must go along.
  Keep this file ASCII only.
#>
param(
    [string]$Target = '',
    [string]$SevenZipDir = ''
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
if (-not $Target) { $Target = Join-Path $repo 'dist' }
if (-not $SevenZipDir) {
    foreach ($d in @((Join-Path $env:ProgramFiles '7-Zip'), (Join-Path ${env:ProgramFiles(x86)} '7-Zip'))) {
        if (Test-Path (Join-Path $d '7z.dll')) { $SevenZipDir = $d; break }
    }
}
if (-not $SevenZipDir -or -not (Test-Path (Join-Path $SevenZipDir '7z.exe')) -or -not (Test-Path (Join-Path $SevenZipDir '7z.dll'))) {
    throw '7-Zip (7z.exe + 7z.dll) not found; install it or give -SevenZipDir.'
}

& dotnet build (Join-Path $repo 'src\W11DI.Gui\W11DI.Gui.csproj') -c Release --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed (exit $LASTEXITCODE)" }
$bin = Join-Path $repo 'src\W11DI\bin\Release\net48'
$guiBin = Join-Path $repo 'src\W11DI.Gui\bin\Release\net48'

New-Item -ItemType Directory -Force -Path $Target | Out-Null
Copy-Item (Join-Path $bin 'W11DI.exe') $Target -Force
if (Test-Path (Join-Path $bin 'W11DI.exe.config')) { Copy-Item (Join-Path $bin 'W11DI.exe.config') $Target -Force }
# The window (W11DI-Gui.exe) uses W11DI.exe as its engine, so it needs no other files.
Copy-Item (Join-Path $guiBin 'W11DI-Gui.exe') $Target -Force
if (Test-Path (Join-Path $guiBin 'W11DI-Gui.exe.config')) { Copy-Item (Join-Path $guiBin 'W11DI-Gui.exe.config') $Target -Force }
Copy-Item (Join-Path $SevenZipDir '7z.exe'), (Join-Path $SevenZipDir '7z.dll') $Target -Force
Copy-Item (Join-Path $SevenZipDir 'License.txt') (Join-Path $Target '7-Zip-License.txt') -Force
# W11DI itself is GPL-3.0; its license text travels with the programs.
Copy-Item (Join-Path $repo 'LICENSE') (Join-Path $Target 'W11DI-License.txt') -Force
# The online lookup has code from DDD (MIT): its notice must go along too.
Copy-Item (Join-Path $repo 'THIRD-PARTY-NOTICES.txt') $Target -Force

& (Join-Path $Target 'W11DI.exe') -Help | Select-Object -First 1
if ($LASTEXITCODE -ne 0) { throw "the published W11DI.exe did not start (exit $LASTEXITCODE)" }
Write-Host "Published to $Target"
Get-ChildItem $Target | ForEach-Object { Write-Host ('  {0,-22} {1,10:N0}' -f $_.Name, $_.Length) }
