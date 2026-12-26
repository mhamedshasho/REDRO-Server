# REDRO Server

**A Windows-first, self-hosted backend and server management platform for developers, technicians and businesses.**

REDRO Server is designed to turn supported Windows 11 and Windows Server hosts into managed self-hosted server nodes. Customers use a guided installer and dashboard; authorized IT administrators handle advanced operations, diagnostics and recovery.

> **Project status:** Early development. The repository contains a Windows monitoring Agent, persistent node identity, HTTPS enrollment API, signed telemetry heartbeats, SQLite node registry, initial administrator authentication and dashboard, plus the first Runtime Manager foundation. The runtime installer, offline WSL/Ubuntu/Docker bundle, PostgreSQL/Supabase-compatible workload stack, production hardening and signed release installer are not complete. Do not expose this development build to the public internet.

## Confirmed platform scope

- Windows 11 x64.
- Windows Server x64 (supported editions must pass the installer's compatibility policy).
- Linux hosts and Windows client versions other than Windows 11 are outside the initial target.

## Product principles

- **Self-hosted first:** customer workloads and data remain on customer-controlled machines.
- **No REDRO usage quotas:** no artificial limits on projects, users, databases, API calls or runtime. Actual capacity is determined by hardware, network conditions and configured safety controls.
- **Offline-friendly installation:** technicians can bring a verified installation bundle to a host with limited or no internet access.
- **Dashboard-first operations:** customers should not need a command line for routine tasks.
- **IT-controlled advanced operations:** privileged actions require explicit authorization, audit records and safe recovery procedures.
- **Recoverable by design:** automatic service recovery, verified backups, clear incidents and documented manual recovery.
- **Open integration:** prefer maintained open-source components and audit each dependency's license, security posture and support status.

## Current implementation

1. Windows monitoring Agent service with hardware, disk, OS and network health collection.
2. Persistent node identity with DPAPI-protected signing key.
3. HTTPS enrollment API with one-time challenge proof and SQLite node registry.
4. Signed heartbeat telemetry with timestamp freshness and replay protection.
5. Initial cookie-based administrator authentication, roles and audit events.
6. Responsive browser dashboard with node overview, node details and audit-log view.
7. Runtime Manager Windows Service foundation: WSL distribution enumeration, bounded readiness probe and safe process invocation.

## Planned capabilities

1. Dedicated Windows service identity and managed WSL2 distribution provisioning.
2. Offline Ubuntu and Docker Engine/Compose deployment.
3. PostgreSQL, authentication, REST, realtime and object storage services.
4. Application deployment and environment management.
5. Verified backups, restore and restore verification.
6. Server Doctor diagnostics and approved repair actions.
7. Signed offline package manifests, resumable installation and rollback.
8. Production security hardening, MFA, tenant isolation and signed releases.

## Repository layout

```text
src/
  Redro.Server.Agent/          Windows monitoring service
  Redro.Server.ControlPlane/   Enrollment API, dashboard and node registry
  Redro.Server.RuntimeManager/ Managed WSL runtime lifecycle service
tests/
  Redro.Server.Agent.Tests/
docs/
  ARCHITECTURE.md
  CONTROL-PLANE-ENROLLMENT.md
  RUNTIME-MANAGER.md
  SECURITY.md
  ROADMAP.md
```

## Runtime Manager design constraint

WSL distributions are registered per Windows user. The REDRO distribution must be imported and managed under the same dedicated Windows identity that runs the Runtime Manager service. It must not be imported under an interactive administrator account and then expected to appear to LocalSystem or LocalService. The installer must provision this identity securely, set restrictive NTFS permissions and verify startup after reboot without an interactive sign-in.

The Runtime Manager does not expose arbitrary shell execution. Its initial readiness probe invokes a fixed executable with an argument list, uses bounded timeouts and does not stop customer workloads when the Windows service is stopped.

## Development

Prerequisites:
- Windows 11 or a supported Windows Server edition.
- .NET 10 SDK.
- PowerShell 7 or Windows PowerShell 5.1.

The solution is `REDRO.Server.sln`. Build and test instructions will be enabled as the Runtime Manager implementation and CI coverage are completed.

## Safety

Do not publish secrets, customer data, private keys, access tokens, database credentials or real server addresses in this repository. Do not expose management interfaces directly to the public internet. Remote administration must use authenticated, encrypted, least-privilege channels with audit logging.

## License

A repository license has not yet been selected. Third-party components will retain their own licenses. Do not assume this project grants redistribution or commercial-use rights until a project license is added.
