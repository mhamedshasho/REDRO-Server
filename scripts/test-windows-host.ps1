[CmdletBinding()]
param(
    [switch]$AsJson
)

$ErrorActionPreference = "Stop"

function New-Check {
    param(
        [string]$Name,
        [ValidateSet("PASS", "WARN", "FAIL")]
        [string]$Status,
        [string]$Actual,
        [string]$Requirement
    )

    [pscustomobject]@{
        Name = $Name
        Status = $Status
        Actual = $Actual
        Requirement = $Requirement
    }
}

$checks = [System.Collections.Generic.List[object]]::new()
$os = Get-CimInstance -ClassName Win32_OperatingSystem
$computer = Get-CimInstance -ClassName Win32_ComputerSystem
$processors = @(Get-CimInstance -ClassName Win32_Processor)
$systemDisk = Get-CimInstance -ClassName Win32_LogicalDisk -Filter "DeviceID='$env:SystemDrive'"

$caption = [string]$os.Caption
$build = [int]$os.BuildNumber
$productType = [int]$os.ProductType
$isSupportedOs = (
    ($productType -eq 1 -and $caption -match "Windows 11" -and $build -ge 22000) -or
    ($productType -eq 3 -and $caption -match "Windows Server 2022" -and $build -ge 20348) -or
    ($productType -eq 3 -and $caption -match "Windows Server 2025" -and $build -ge 26100)
)

$checks.Add((New-Check -Name "Operating system" -Status $(if ($isSupportedOs) { "PASS" } else { "FAIL" }) -Actual "$caption (build $build)" -Requirement "Windows 11, Windows Server 2022, or Windows Server 2025"))
$architecture = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()
$checks.Add((New-Check -Name "Architecture" -Status $(if ($architecture -eq "X64") { "PASS" } else { "FAIL" }) -Actual $architecture -Requirement "x64"))

$logicalCores = ($processors | Measure-Object -Property NumberOfLogicalProcessors -Sum).Sum
$checks.Add((New-Check -Name "CPU" -Status $(if ($logicalCores -ge 4) { "PASS" } else { "FAIL" }) -Actual "$logicalCores logical processors" -Requirement "At least 4 logical processors"))

$totalMemoryGiB = [math]::Round($computer.TotalPhysicalMemory / 1GB, 1)
$memoryStatus = if ($totalMemoryGiB -ge 8) { "PASS" } else { "FAIL" }
$checks.Add((New-Check -Name "Memory" -Status $memoryStatus -Actual "$totalMemoryGiB GiB RAM" -Requirement "At least 8 GiB RAM; 16 GiB or more recommended"))

$freeDiskGiB = [math]::Round($systemDisk.FreeSpace / 1GB, 1)
$diskStatus = if ($freeDiskGiB -ge 80) { "PASS" } elseif ($freeDiskGiB -ge 40) { "WARN" } else { "FAIL" }
$checks.Add((New-Check -Name "System drive free space" -Status $diskStatus -Actual "$freeDiskGiB GiB free on $env:SystemDrive" -Requirement "80 GiB recommended; less than 40 GiB is a blocker"))

$hypervisorPresent = [bool]$computer.HypervisorPresent
$firmwareVirtualization = @($processors | Where-Object { $_.VirtualizationFirmwareEnabled -eq $true }).Count -gt 0
$virtualizationAvailable = $hypervisorPresent -or $firmwareVirtualization
$virtualizationActual = "HypervisorPresent=$hypervisorPresent; FirmwareVirtualization=$firmwareVirtualization"
$checks.Add((New-Check -Name "Hardware virtualization" -Status $(if ($virtualizationAvailable) { "PASS" } else { "FAIL" }) -Actual $virtualizationActual -Requirement "Hardware virtualization enabled and available to Windows"))

$wslCommand = Get-Command wsl.exe -ErrorAction SilentlyContinue
$wslStatus = if ($wslCommand) { "PASS" } else { "WARN" }
$wslActual = if ($wslCommand) { "wsl.exe is available" } else { "WSL is not installed or not on PATH" }
$checks.Add((New-Check -Name "WSL availability" -Status $wslStatus -Actual $wslActual -Requirement "The REDRO installer will provision the managed runtime; no manual WSL setup is expected"))

$summary = [pscustomobject]@{
    Product = "REDRO Server"
    CheckTimeUtc = [DateTimeOffset]::UtcNow
    Supported = -not ($checks | Where-Object Status -eq "FAIL")
    Checks = @($checks)
}

if ($AsJson) {
    $summary | ConvertTo-Json -Depth 5
}
else {
    $checks | Format-Table -AutoSize
    if ($summary.Supported) {
        Write-Host "Host preflight passed. Warnings, if any, should be reviewed before installation."
    }
    else {
        Write-Error "Host preflight failed. Resolve all FAIL checks before installing REDRO Server."
    }
}

if (-not $summary.Supported) {
    exit 1
}
