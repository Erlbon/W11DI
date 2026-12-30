<#
  check-staged.ps1 - the pre-commit gate (copied in spirit from W11PPI, 2026-11-28).
  Patch scripts have turned a backslash-n into a real line break in other repos. For every staged file:
    .ps1                                   must parse, and stay ASCII only
    .cs .csproj .props .sln .ps1 .json .xaml .xml .md .txt   no control characters (below 32 except tab, LF, CR)
  If any .cs/.csproj/.props file is staged, the solution must also build.
  Exit code 1 blocks the commit. Keep this file ASCII only.
#>
$ErrorActionPreference = 'Stop'
$files = @(& git diff --cached --name-only --diff-filter=ACM)
$fail = 0
$needBuild = $false
foreach ($f in $files) {
    if (-not (Test-Path -LiteralPath $f)) { continue }
    $ext = [IO.Path]::GetExtension($f).ToLower()
    $bytes = [IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $f).Path)
    if ($ext -eq '.ps1') {
        $errs = $null
        [void][System.Management.Automation.Language.Parser]::ParseFile((Resolve-Path -LiteralPath $f).Path, [ref]$null, [ref]$errs)
        if ($errs) { $fail++; Write-Host "pre-commit: syntax error in ${f}: $($errs[0])" }
        $hi = @($bytes | Where-Object { $_ -gt 127 })
        if ($hi.Count -gt 0) { $fail++; Write-Host "pre-commit: $f has non-ASCII bytes; .ps1 files must stay ASCII" }
    }
    if (@('.cs', '.csproj', '.props', '.sln', '.ps1', '.json', '.xaml', '.xml', '.md', '.txt') -contains $ext) {
        $bad = @($bytes | Where-Object { $_ -lt 32 -and $_ -ne 9 -and $_ -ne 10 -and $_ -ne 13 })
        if ($bad.Count -gt 0) { $fail++; Write-Host "pre-commit: control character in $f (a backslash escape turned into a real character?)" }
    }
    if (@('.cs', '.csproj', '.props') -contains $ext) { $needBuild = $true }
}
if ($fail -eq 0 -and $needBuild) {
    $root = (& git rev-parse --show-toplevel).Trim()
    & dotnet build (Join-Path $root 'W11DI.sln') --nologo -v q | Out-Null
    if ($LASTEXITCODE -ne 0) { $fail++; Write-Host "pre-commit: dotnet build failed (run it to see why)" }
}
if ($fail) { exit 1 } else { exit 0 }
