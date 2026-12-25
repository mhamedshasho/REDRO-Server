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

$installDirectory = Join-Path $env:ProgramFiles "REDRO\Server Agent"
$dataDirectory = Join-Path $env:ProgramData "REDRO\Server Agent"
New-Item -ItemType Directory -Force -Path $installDirectory | Out-Null
New-Item -ItemType Directory -Force -Path $dataDirectory | Out-Null

# Restrict node identity and local diagnostic data to the service and trusted administrators.
& icacls.exe $dataDirectory /inheritance:r /grant:r "SYSTEM:(OI)(CI)F" "BUILTIN\Administrators:(OI)(CI)F" "NT AUTHORITY\LOCAL SERVICE:(OI)(CI)M" | Out-Null
if ($LASTEXITCODE -ne 0) {
    throw "Could not secure the REDRO data directory ACL."
}
Copy-Item -Path (Join-Path (Split-Path -Parent $agentPath) "*") -Destination $installDirectory -Recurse -Force

# The LocalService account needs read/execute access to the installed binaries.
& icacls.exe $installDirectory /grant "NT AUTHORITY\LOCAL SERVICE:(OI)(CI)RX" | Out-Null
if ($LASTEXITCODE -ne 0) {
    throw "Could not grant the agent service read/execute access to its installation directory."
}

$installedAgentPath = Join-Path $installDirectory "Redro.Server.Agent.exe"
if (-not (Test-Path -LiteralPath $installedAgentPath -PathType Leaf)) {
    throw "Agent copy failed. No Windows Service was created."
}

$binaryPath = '"' + $installedAgentPath + '"'
New-Service -Name $serviceName -DisplayName $displayName -Description "Local monitoring agent for REDRO Server." -BinaryPathName $binaryPath -StartupType Automatic | Out-Null

# Run with the low-privilege built-in LocalService identity, not LocalSystem.
& sc.exe config $serviceName obj= "NT AUTHORITY\LocalService" password= "" | Out-Null
if ($LASTEXITCODE -ne 0) {
    & sc.exe delete $serviceName | Out-Null
    throw "Could not assign the least-privilege LocalService identity."
}

# Restart the service after unexpected process failure. This cannot power on a switched-off PC.
& sc.exe failure $serviceName reset= 86400 actions= restart/60000/restart/60000/restart/60000 | Out-Null
if ($LASTEXITCODE -ne 0) {
    & sc.exe delete $serviceName | Out-Null
    throw "Could not configure Windows Service recovery actions. The partially installed service was scheduled for removal."
}

try {
    Start-Service -Name $serviceName
    Write-Host "REDRO Server Agent installed and started."
}
catch {
    Write-Warning "The service was installed but did not start. Inspect Windows Event Viewer before retrying."
    throw
}
