# REDRO Server — Windows Workload Runtime Plan

## Product boundary

REDRO Server is installed and administered as a Windows product. The Windows host owns installation, service lifecycle, firewall policy, local dashboard access, storage placement, updates, and recovery.

Initial targets:
- Windows 11 x64
- Windows Server 2022
- Windows Server 2025

Windows 10 and Linux hosts are not supported targets for this release line.

## Two runtime layers

### Native Windows services

- **REDRO Control Plane** — dashboard, local administration API, project metadata, audit records, and installation status.
- **REDRO Workload Ingress** — loopback-only entry point for published applications.
- **REDRO Agent** — host telemetry and health reporting.
- **REDRO Runtime Supervisor (planned)** — controls workload runtime lifecycle and coordinates safe start, stop, update, and recovery operations.

Control Plane and Workload Ingress are configured for Windows Service hosting. The Agent already uses Windows Service hosting integration.

The Control Plane default SQLite path is under ProgramData\REDRO\Server\Data. The installer must create this directory and grant write access only to the Control Plane service identity, SYSTEM, and local administrators. The application installation directory must remain read-only to service identities.

### Managed Linux workload runtime

The preferred path for Supabase-like services is a REDRO-managed WSL2 distribution with Docker Engine and pinned Docker Compose workloads. Docker Desktop is not a production dependency.

This WSL2 approach remains a design target until it passes the validation gates below. The installer must provision it from local, version-pinned assets; customer machines must not need to download Linux packages or container images.

Planned modular services:
- PostgreSQL
- Authentication
- REST API
- Realtime
- Object storage
- Functions runtime
- API gateway
- Metrics and logs

Each service needs a pinned image digest, health check, resource policy, persistent volume mapping, startup dependency, and independent upgrade/rollback plan. Do not treat the complete stack as one opaque container.

## WSL2 service identity and boot lifecycle

WSL distributions are registered in a Windows user context. The installer must not import a distribution under an interactive technician account and expect a Windows service running as LocalSystem or LocalService to see it.

The runtime spike must establish a dedicated, non-interactive local service identity and prove that:

1. The distribution can be imported and started under the selected identity.
2. Windows Service Control Manager can start the runtime after cold boot without an interactive login.
3. systemd starts Docker Engine and the required REDRO workloads.
4. Runtime stop/start does not corrupt persistent volumes.
5. The service identity cannot modify REDRO binaries or unrelated customer data.
6. The distribution survives Windows updates and WSL package updates.
7. The design works on Windows 11, Server 2022, and Server 2025.

If these conditions cannot be met reliably, do not ship a WSL2 production installer. Re-evaluate a dedicated Hyper-V appliance for supported Windows editions or a native Windows service stack with a reduced feature set.

## Network boundaries

- Control Plane: local administrative access by default; HTTPS required for management APIs.
- Workload Ingress: loopback-only Windows listener.
- PostgreSQL: private to the managed workload network; never open a public Windows Firewall rule.
- Internal service ports: not published to the host unless a reviewed gateway route requires it.
- Cloudflare Tunnel: optional customer-owned remote access; route only to Workload Ingress.
- No tunnel route to Control Plane, PostgreSQL, Docker API, WSL management ports, or Windows administration ports.

Windows-to-WSL networking and restart behavior must be tested on every supported Windows family. Do not assume Windows 11 mirrored networking is available on Windows Server.

## Offline technician package

The final kit must include:
- Signed REDRO Setup bootstrapper.
- Self-contained Windows x64 Control Plane, Workload Ingress, Agent, and Runtime Supervisor.
- Approved WSL2 installation assets and a version-pinned Ubuntu root filesystem.
- Pinned Docker Engine and Compose packages for the bundled distribution.
- Every required container image, pinned by digest.
- Configuration templates with generated per-install secrets.
- Health-check and recovery tools.
- SHA-256 manifest and signed release metadata.

The package builder must fail if any referenced image, package, checksum, or executable is missing. It must never silently fall back to online downloads.

## Data and recovery

- PostgreSQL data must live in an explicitly managed persistent volume, not a disposable container layer.
- Database backups must be application-consistent and periodically restore-tested.
- WSL distribution exports are supplemental disaster-recovery artifacts, not a replacement for PostgreSQL-aware backups.
- Updates must preserve data volumes, verify health, and roll back service versions on failure.
- Uninstall must preserve customer data unless the owner explicitly chooses destructive removal.

## Installer sequence

1. Verify Windows edition/build, x64 architecture, CPU, RAM, free space, and virtualization.
2. Verify installer signature and every payload hash.
3. Create REDRO directories and service identities with restrictive ACLs.
4. Enable required Windows optional features and handle mandatory reboot/resume.
5. Provision the managed WSL2 distribution from offline assets.
6. Install and validate Docker Engine and Compose inside the distribution.
7. Load pinned workload images and initialize persistent volumes.
8. Install native Windows services and configure startup dependencies.
9. Generate secrets and configure local HTTPS certificates.
10. Apply minimal firewall rules and verify internal ports are not publicly reachable.
11. Initialize the platform and open first-run Owner setup.
12. Run health, reboot, and backup/restore checks.

## Release gates

The WSL2 runtime remains experimental until all of the following pass on clean Windows 11, Server 2022, and Server 2025 machines:

- Offline installation with networking disconnected.
- Installation under a non-interactive service identity.
- Cold boot and automatic service recovery without user login.
- WSL and Docker startup after Windows update/reboot.
- Persistent data across service and host restarts.
- Windows-to-WSL routing without exposing internal ports.
- Database backup and successful restore.
- Upgrade and rollback without data loss.
- Resource limits and graceful shutdown.
- No dependency on Docker Desktop, Visual Studio, Node.js, or customer-installed .NET SDK.

Until these gates pass, REDRO must describe the Linux workload runtime as a development target, not a production-ready feature.
