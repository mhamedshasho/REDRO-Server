[CmdletBinding()]
param(
    [string]$KitDirectory = (Split-Path -Parent $PSScriptRoot)
)

$ErrorActionPreference = "Stop"
$root = [IO.Path]::GetFullPath($KitDirectory)
$rootPrefix = $root.TrimEnd('\') + '\'
$manifestPath = Join-Path $root "SHA256SUMS.txt"

if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) {
    throw "SHA256SUMS.txt was not found in the technician kit root."
}

$expected = @{}
$lineNumber = 0
foreach ($line in Get-Content -LiteralPath $manifestPath) {
    $lineNumber++
    if ([string]::IsNullOrWhiteSpace($line)) {
        continue
    }

    if ($line -notmatch '^([A-Fa-f0-9]{64})  (.+)$') {
        throw "Invalid SHA-256 manifest entry at line $lineNumber."
    }

    $expectedHash = $matches[1].ToUpperInvariant()
    $relativePath = $matches[2].Replace('/', '\')
    if ([IO.Path]::IsPathRooted($relativePath) -or
        @($relativePath.Split('\') | Where-Object { $_ -eq '..' -or $_ -eq '.' }).Count -gt 0) {
        throw "Unsafe path in SHA-256 manifest at line $lineNumber."
    }

    $filePath = [IO.Path]::GetFullPath((Join-Path $root $relativePath))
    if (-not $filePath.StartsWith($rootPrefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Manifest path escapes the technician kit root at line $lineNumber."
    }

    if ($expected.ContainsKey($relativePath)) {
        throw "Duplicate manifest path: $relativePath"
    }

    if (-not (Test-Path -LiteralPath $filePath -PathType Leaf)) {
        throw "Required technician kit file is missing: $relativePath"
    }

    $actualHash = (Get-FileHash -LiteralPath $filePath -Algorithm SHA256).Hash.ToUpperInvariant()
    if (-not [string]::Equals($expectedHash, $actualHash, [StringComparison]::Ordinal)) {
        throw "SHA-256 mismatch: $relativePath"
    }

    $expected[$relativePath] = $true
}

if ($expected.Count -eq 0) {
    throw "SHA-256 manifest contains no files."
}

$actualFiles = Get-ChildItem -LiteralPath $root -File -Recurse |
    Where-Object { -not $_.FullName.Equals($manifestPath, [StringComparison]::OrdinalIgnoreCase) }

foreach ($file in $actualFiles) {
    $relative = $file.FullName.Substring($rootPrefix.Length)
    if (-not $expected.ContainsKey($relative)) {
        throw "Unlisted file found in technician kit: $relative"
    }
}

if ($actualFiles.Count -ne $expected.Count) {
    throw "Manifest file count does not match the technician kit contents."
}

Write-Host "REDRO technician kit verified: $($expected.Count) files passed SHA-256 checks."
