#requires -Version 7.0
[CmdletBinding()]
param([Parameter(Mandatory)][string]$RestoreLog)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
# Baseline from the existing 0.23.0 graph. A change to the advisory, package,
# version or severity requires review. Do not regenerate this list during CI.
$baseline = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'nuget-audit-baseline.txt')
$observed = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($line in [IO.File]::ReadAllLines((Resolve-Path -LiteralPath $RestoreLog).ProviderPath)) {
    if ($line -notmatch '\bNU19[0-9]{2}:') { continue }
    # NuGet localizes its prose. Only the code, package ID, version and URL are stable.
    if ($line -notmatch '\b(NU190[23]):.*?["'']([\w.-]+)["'']\s+([0-9][\w.+-]*).*?https://github\.com/advisories/(GHSA-[\w-]+)') {
        throw "Unrecognized NuGet audit result: $line"
    }
    $key = "$($Matches[1]) $($Matches[2]) $($Matches[3]) $($Matches[4])"
    if ($key -notin $baseline) { throw "New NuGet advisory requires review: $line" }
    if ($observed.Add($key)) { Write-Warning "Existing NuGet advisory: $key" }
}
