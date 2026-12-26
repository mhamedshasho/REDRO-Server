# REDRO Server Architecture

## Product scope

REDRO Server targets Windows 11 x64 and Windows Server x64 only. Supported Windows Server editions must pass explicit installer compatibility checks. Linux hosts and Windows client versions other than Windows 11 are outside the initial scope.

## Runtime boundaries

- **Windows Agent:** .NET Worker Service installed as a Windows Service. Runs under a low-privilege identity.
- **Node identity:** stable GUID plus an ECDSA P-256 signing key. The private key is DPAPI machine-protected and persisted under ProgramData with restrictive NTFS ACLs.
- **Control plane:** ASP.NET Core API with SQLite persistence for initial node enrollment. It must not be required for local workloads to keep running.
- **Enrollment:** one-time bootstrap secret authorizes a short-lived challenge; the node proves possession of its ECDSA P-256 private key by signing the challenge. The API requires HTTPS, applies per-IP rate limiting and persists only the node public key.
- **Heartbeat and telemetry:** enrolled nodes send signed timestamp, nonce and health snapshots over HTTPS. The control plane verifies signatures, freshness and replay protection.
- **Runtime Manager:** separate .NET Windows Service responsible for the managed WSL distribution lifecycle and readiness. It does not accept arbitrary shell commands and does not stop customer workloads when it stops.
- **Workload services:** PostgreSQL, authentication, REST, realtime, object storage and application workloads run as separately managed components inside the customer-controlled runtime.
- **IT operations:** authenticated, audited, narrowly scoped operations. No unrestricted public PowerShell endpoint.

## WSL identity and boot behavior

WSL distributions are registered per Windows user. The managed REDRO distribution must be imported under the same dedicated local Windows identity that runs the Runtime Manager service. A distribution registered under an interactive administrator account is not automatically visible to LocalSystem, LocalService or another service account.

The installer must provision the dedicated identity without writing its password to application configuration or logs, import the distribution under that identity, apply restrictive NTFS ACLs, configure automatic Windows service startup and validate the distribution after a cold reboot before an interactive user signs in. This behavior is a release-gate integration test on every supported Windows edition.

## Offline and recovery behavior

1. Local workloads start independently of the central dashboard.
2. The agent records local health while internet connectivity is unavailable.
3. Remote telemetry uses bounded queues and retry backoff.
4. When connectivity returns, the agent reconnects and reports current health plus relevant incident history.
5. A powered-off computer cannot receive remote commands. Automatic recovery after power restoration depends on BIOS/UEFI AC-power recovery, supported hardware and Windows startup configuration.
6. If the dashboard/control plane is unavailable, the local server must continue hosting workloads.
7. Runtime Manager upgrades and restarts must not delete or reset customer data.

## Technology decisions

- .NET 10 for Windows services and ASP.NET Core.
- Microsoft.Extensions.Hosting.WindowsServices for Windows Service integration.
- Windows-native APIs for host metrics and service lifecycle.
- WSL2 as the managed Linux runtime, subject to Windows edition and virtualization compatibility checks.
- Docker Engine and Compose inside the managed Linux distribution; do not assume Docker Desktop is a production server runtime.
- PostgreSQL and Supabase-compatible components are deployed as separately managed services, not embedded into the Windows Agent.
- Remote networking must use an audited encrypted overlay or mutually authenticated TLS design.

## Security boundaries

- Never accept arbitrary shell commands from an unauthenticated network.
- Separate customer operations from IT administrator operations.
- Require explicit authorization, least privilege and audit events for privileged actions.
- Store secrets using Windows-protected storage and avoid logging credentials.
- Sign releases and verify installer/update signatures.
- Updates must support staged rollout and rollback.
- Never expose database ports or administrative shells publicly by default.
