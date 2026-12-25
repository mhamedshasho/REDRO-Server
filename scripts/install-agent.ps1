[CmdletBinding()]
param(
    [string]$PublishDirectory = (Join-Path $PSScriptRoot "..\artifacts\publish\win-x64")
)

$ErrorActionPreference = "Stop"
$serviceName = "RedroServerAgent"
$displayName = "REDRO Server Agent"
$agentPath = Join-Path (Resolve-Path $PublishDirectory).Path "Redro.Server.Agent.exe"

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = [Security.Principal.WindowsPrincipal]::new($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw "Run this installer from an elevated PowerShell session."
}

if (-not (Test-Path -LiteralPath $agentPath -PathType Leaf)) {
    throw "Agent executable not found: $agentPath. Run scripts\publish-agent.ps1 first."
}

$runtime = & dotnet --list-runtimes 2>$null
if ($LASTEXITCODE -ne 0 -or -not ($runtime -match "Microsoft.NETCore.App 10\.")) {
    throw ".NET 10 runtime is required. Install the supported .NET 10 runtime before installing the agent."
}

$existing = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
if ($null -ne $existing) {
    throw "Service $serviceName already exists. Use the upgrade procedure; do not overwrite an installed service."
}

$binaryPath = '"' + $agentPath + '"'
New-Service -Name $serviceName -DisplayName $displayName -Description "Local monitoring agent for REDRO Server." -BinaryPathName $binaryPath -StartupType Automatic | Out-Null

# Restart the service after unexpected process failure. This cannot power on a switched-off PC.
& sc.exe failure $serviceName reset= 86400 actions= restart/60000/restart/60000/restart/60000 | Out-Null
if ($LASTEXITCODE -ne 0) {
    Remove-Service -Name $serviceName -ErrorAction SilentlyContinue
    throw "Could not configure Windows Service recovery actions."
}

try {
    Start-Service -Name $serviceName
    Write-Host "REDRO Server Agent installed and started."
}
catch {
    Write-Warning "The service was installed but did not start. Inspect Windows Event Viewer before retrying."
    throw
}
