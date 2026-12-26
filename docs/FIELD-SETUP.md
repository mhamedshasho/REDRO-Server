# REDRO Server — Field Setup

## Technician workflow

The technician brings a prepared REDRO USB/external drive. The customer should not need to install developer tools, download runtimes, or type commands.

1. Confirm the PC is supported: Windows 11 x64, Windows Server 2022, or Windows Server 2025.
2. Connect the technician drive, run `Diagnostics\verify-technician-kit.ps1` and `Diagnostics\test-windows-host.ps1`, then resolve all FAIL results.
3. Run the signed REDRO Setup application as Administrator (installer is a release requirement and is not available yet).
4. Let Setup install and configure the Control Plane, Workload Ingress, and Agent.
5. Open the local dashboard, create/confirm the Owner account, and run the built-in health check.
6. Add the customer's applications only after local health checks pass.
7. Configure remote access only if requested. The customer owns their Cloudflare account and Tunnel; it is optional and is not needed for local/LAN hosting.

## Preparing the offline payload

On the technician's preparation PC, install the .NET 10 SDK once, clone/download the REDRO Server source, then run:

```powershell
.\scripts\prepare-technician-kit.ps1
```

The script publishes self-contained Windows x64 builds for all three server components, includes the Windows host preflight diagnostic, and creates a SHA-256 manifest covering the complete package under `artifacts\technician-kit`. It does not modify a customer PC.

## What to keep on the technician drive

- The generated `artifacts\technician-kit` folder.
- The signed REDRO Setup installer, when released.
- A separate backup drive for customer-authorized backups (never mix customer backups).
- The matching release notes and SHA-256 manifest.

The current payload builder is an engineering preparation step. It is not yet a complete installer: service registration, HTTPS certificate provisioning, firewall policy, upgrade/rollback, and a guided first-run wizard must be completed and tested before field deployment.

## Optional remote access

Cloudflare is not a base installation requirement. Only when the customer requests public HTTPS access:
- The customer creates and controls their own Cloudflare account and Tunnel.
- REDRO will guide the customer through connecting it.
- Never place a shared REDRO-owned Tunnel token in the technician kit.

## Current status

REDRO Server is in early development and is not approved for production installation. Do not use this prototype to host customer production workloads until the release gates in the roadmap pass.
