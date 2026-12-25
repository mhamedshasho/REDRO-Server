# Initial Windows Agent Installation

 > Development preview only. The agent can enroll with the Control Plane and report signed health telemetry. The dashboard is read-only for node monitoring; remote workload management is not implemented. Do not deploy it as a production server manager.

## Requirements

- Windows 11, or a suitably patched Windows 10 22H2 installation.
- .NET 10 SDK on the build machine.
- .NET 10 runtime on the target machine.
- PowerShell running as Administrator for service installation.
- x64 Windows for the current publish script.

## Build and publish

From the repository root:

```powershell
dotnet restore .\REDRO.Server.sln
dotnet build .\REDRO.Server.sln --configuration Release
.\scripts\publish-agent.ps1
```

## Install the Windows Service

Open an elevated PowerShell window:

```powershell
.\scripts\install-agent.ps1
Get-Service RedroServerAgent
```

The service is configured for automatic startup and Windows Service recovery after unexpected process failure.

## Inspect logs

The initial agent writes structured events to the Windows Service process logging provider. Use Event Viewer and the configured .NET logging output to inspect service startup and health snapshots.

## Uninstall

From elevated PowerShell:

```powershell
.\scripts\uninstall-agent.ps1
```

The uninstall script removes the Windows Service but intentionally leaves published files and diagnostic data in place.

## Control Plane dashboard

When the Control Plane is running with HTTPS enabled and an initial Owner account has been created using `REDRO_BOOTSTRAP_ADMIN_USERNAME` and `REDRO_BOOTSTRAP_ADMIN_PASSWORD`, open the Control Plane base URL in a browser and sign in. The dashboard displays registered nodes, their latest telemetry and an administrator audit view. The dashboard uses secure, same-origin session cookies and requires HTTPS.

The bootstrap Owner is created only when the administrator database is empty. Store bootstrap credentials in the host's protected deployment configuration, do not commit them to source control, and remove the bootstrap password from the runtime environment after the initial account has been created.

## Current limitations

- No remote terminal or PowerShell execution.
- No database or application installation.
- No automatic power-on after power loss; configure firmware AC power recovery and consider a UPS.
- No claim of production readiness.


## Node identity storage

On first service startup, the agent creates a stable node ID and an ECDSA P-256 signing key. The private key is protected with Windows DPAPI machine scope; it is not written to disk in plaintext.

The identity file is stored at:

```text
%ProgramData%\REDRO\Server Agent\identity.json
```

The installer restricts this directory to SYSTEM, local Administrators and the LocalService agent account. Do not copy this file to another computer as a way to clone a node. A Windows image or machine restore may require an explicit identity recovery/re-enrollment process. If the file is corrupt or cannot be decrypted, the agent fails closed instead of silently generating a new identity.
