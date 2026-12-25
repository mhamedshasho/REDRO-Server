[CmdletBinding()]
param(
    [ValidateSet("win-x64", "win-arm64")]
    [string]$Runtime = "win-x64"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root "src\Redro.Server.Agent\Redro.Server.Agent.csproj"
$output = Join-Path $root "artifacts\publish\$Runtime"

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw ".NET 10 SDK is required. Install it from https://dotnet.microsoft.com/download/dotnet/10.0"
}

New-Item -ItemType Directory -Force -Path $output | Out-Null
dotnet publish $project --configuration Release --runtime $Runtime --self-contained false --output $output

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

Write-Host "Published REDRO Server Agent to: $output"
Write-Host "This framework-dependent build requires the .NET 10 runtime on the target PC."
