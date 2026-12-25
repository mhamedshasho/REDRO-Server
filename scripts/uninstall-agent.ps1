[CmdletBinding(SupportsShouldProcess)]
param()

$ErrorActionPreference = "Stop"
$serviceName = "RedroServerAgent"

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = [Security.Principal.WindowsPrincipal]::new($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw "Run this script from an elevated PowerShell session."
}

$service = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
if ($null -eq $service) {
    Write-Host "REDRO Server Agent is not installed."
    exit 0
}

if ($PSCmdlet.ShouldProcess($serviceName, "Stop and remove Windows service")) {
    if ($service.Status -ne "Stopped") {
        Stop-Service -Name $serviceName -Force
        (Get-Service -Name $serviceName).WaitForStatus("Stopped", [TimeSpan]::FromSeconds(30))
    }

    & sc.exe delete $serviceName | Out-Null
    if ($LASTEXITCODE -ne 0) {
        throw "Windows could not remove the service."
    }

    Write-Host "REDRO Server Agent service removed. Published files and diagnostic logs were not deleted."
}
