[CmdletBinding()]
param(
    [ValidateSet("win-x64")]
    [string]$Runtime = "win-x64",
    [string]$OutputDirectory = (Join-Path (Split-Path -Parent $PSScriptRoot) "artifacts\technician-kit")
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$solution = Join-Path $root "REDRO.Server.sln"
$projects = @(
    @{ Name = "ControlPlane"; Project = "src\Redro.Server.ControlPlane\Redro.Server.ControlPlane.csproj" },
    @{ Name = "WorkloadIngress"; Project = "src\Redro.Server.WorkloadIngress\Redro.Server.WorkloadIngress.csproj" },
    @{ Name = "Agent"; Project = "src\Redro.Server.Agent\Redro.Server.Agent.csproj" }
)

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw ".NET 10 SDK is required on the technician-kit preparation PC."
}

$sdk = & dotnet --list-sdks
if ($LASTEXITCODE -ne 0 -or -not ($sdk -match "^10\.")) {
    throw ".NET 10 SDK was not found. Install it on the preparation PC, then run this script again."
}

if (-not (Test-Path -LiteralPath $solution -PathType Leaf)) {
    throw "Run this script from the REDRO Server repository. Solution file was not found."
}

$outputRoot = [IO.Path]::GetFullPath($OutputDirectory)
$defaultOutputRoot = [IO.Path]::GetFullPath((Join-Path $root "artifacts\technician-kit"))
$repositoryRoot = [IO.Path]::GetFullPath($root).TrimEnd('\') + '\'
if ($outputRoot.Equals($root, [StringComparison]::OrdinalIgnoreCase) -or
    ($outputRoot.StartsWith($repositoryRoot, [StringComparison]::OrdinalIgnoreCase) -and
     -not $outputRoot.Equals($defaultOutputRoot, [StringComparison]::OrdinalIgnoreCase))) {
    throw "Use the default artifacts\technician-kit folder or choose an output directory outside the source repository."
}

Write-Host "[1/4] Restoring the solution packages..."
& dotnet restore $solution --runtime $Runtime
if ($LASTEXITCODE -ne 0) { throw "Runtime-specific package restore failed. No technician kit was created." }

if (Test-Path -LiteralPath $outputRoot) {
    Remove-Item -LiteralPath $outputRoot -Recurse -Force
}
$payloadRoot = Join-Path $outputRoot "Payload"
New-Item -ItemType Directory -Path $payloadRoot -Force | Out-Null

$index = 0
foreach ($item in $projects) {
    $index++
    $projectPath = Join-Path $root $item.Project
    $publishPath = Join-Path $payloadRoot $item.Name
    Write-Host "[$($index + 1)/5] Publishing $($item.Name) as self-contained $Runtime..."
    & dotnet publish $projectPath --configuration Release --runtime $Runtime --self-contained true --no-restore --output $publishPath -p:UseAppHost=true
    if ($LASTEXITCODE -ne 0) {
        throw "Publishing $($item.Name) failed. The technician kit is incomplete."
    }
    if (-not (Get-ChildItem -LiteralPath $publishPath -Filter "*.exe" -File)) {
        throw "No Windows executable was produced for $($item.Name)."
    }
}

Write-Host "[5/5] Adding diagnostics and creating the SHA-256 manifest..."
$diagnosticsRoot = Join-Path $outputRoot "Diagnostics"
New-Item -ItemType Directory -Path $diagnosticsRoot -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $PSScriptRoot "test-windows-host.ps1") -Destination (Join-Path $diagnosticsRoot "test-windows-host.ps1") -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot "verify-technician-kit.ps1") -Destination (Join-Path $diagnosticsRoot "verify-technician-kit.ps1") -Force

$notes = @'
REDRO SERVER — TECHNICIAN KIT

Payload:
- ControlPlane: administrator dashboard and management API.
- WorkloadIngress: isolated local application ingress.
- Agent: Windows host monitoring service.
- Diagnostics: Windows compatibility preflight and SHA-256 verification.

This kit contains self-contained Windows x64 application builds. The customer PC does not need the .NET runtime installed.

IMPORTANT:
This is a prepared application payload, not yet a one-click installer.
Do not manually register services or expose ports until the signed REDRO installer
and service configuration are provided by a later release.

Run Diagnostics\verify-technician-kit.ps1 and Diagnostics\test-windows-host.ps1 before installation.
For installation, use the supported REDRO Setup application when available.
Keep this kit offline and protect it from unauthorized modification.
Verify files against SHA256SUMS.txt after copying.
'@
Set-Content -LiteralPath (Join-Path $outputRoot "READ-ME-FIRST.txt") -Value $notes -Encoding UTF8

$manifestPath = Join-Path $outputRoot "SHA256SUMS.txt"
$hashLines = Get-ChildItem -LiteralPath $outputRoot -File -Recurse |
    Where-Object { -not $_.FullName.Equals($manifestPath, [StringComparison]::OrdinalIgnoreCase) } |
    Sort-Object FullName |
    ForEach-Object {
        $hash = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
        $relative = $_.FullName.Substring($outputRoot.Length).TrimStart('\')
        "$hash  $relative"
    }
Set-Content -LiteralPath $manifestPath -Value $hashLines -Encoding UTF8

Write-Host ""
Write-Host "Technician payload prepared: $outputRoot"
Write-Host "Verify copied files using SHA256SUMS.txt."
Write-Host "No customer machine changes were made."
