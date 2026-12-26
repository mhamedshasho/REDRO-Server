# REDRO Server Architecture

## Scope of the first milestone

The first milestone is a Windows service that starts reliably, gathers local health information and writes structured logs. It is deliberately not a remote administration endpoint.

## Runtime boundaries

- **Windows Agent:** .NET Worker Service installed as a Windows Service. Runs under the low-privilege LocalService identity.
- **Node identity:** stable GUID plus an ECDSA P-256 signing key. The private key is DPAPI machine-protected and persisted under ProgramData with restrictive NTFS ACLs. The public key is available to the future enrollment protocol.
- **Identity recovery:** corrupted or undecryptable identity data stops agent startup rather than silently creating a new node identity. Administrators must use an explicit recovery/re-enrollment procedure.
- **Control Plane:** ASP.NET Core management API, configured for Windows Service hosting. Its default SQLite database is stored under `%ProgramData%\\REDRO\\Server\\Data`; the installer must create that directory and apply restrictive ACLs for the service identity. It must not be required for local workloads to keep running.
- **Enrollment:** one-time bootstrap secret authorizes a short-lived challenge; the node proves possession of its ECDSA P-256 private key by signing the challenge. The API requires HTTPS, applies per-IP rate limiting and persists only the node public key.
- **Heartbeat and telemetry:** enrolled nodes send a signed timestamp, nonce and health snapshot every 30 seconds over HTTPS. The signature covers the canonical timestamp/nonce plus a SHA-256 digest of the serialized telemetry. The control plane verifies the signature, rejects stale timestamps and replayed nonces, validates metric ranges and payload sizes, stores nonce consumption in SQLite, and persists the latest health snapshot per node. Telemetry currently includes host identity, OS, agent version, uptime, CPU, memory, disk and network-interface counters.
- **Workload Ingress:** separate ASP.NET Core process configured for Windows Service hosting. It binds to loopback only and routes configured application slugs to approved loopback upstreams. It is not an administrative endpoint.\n- **Node services (future):** separately managed database, storage, application and monitoring components.
- **IT operations (future):** authenticated, audited, narrowly scoped operations. No unrestricted public PowerShell endpoint.

## Offline and recovery behavior

1. Local services start independently of the central dashboard.
2. The agent records local health even while the internet is unavailable.
3. Remote telemetry is queued with bounded disk usage and retried with exponential backoff and jitter.
4. When connectivity returns, the agent reconnects and reports current health plus relevant incident history.
5. A powered-off computer cannot receive remote commands. Automatic recovery after power restoration depends on BIOS/UEFI AC-power recovery, supported hardware and Windows startup configuration. Wake-on-LAN requires a reachable network path or another always-on device.
6. If the dashboard/control plane is unavailable, the local server must continue hosting workloads.

## Windows support

Supported host targets are Windows 11 x64, Windows Server 2022, and Windows Server 2025. Windows 10, Windows 7, and Linux hosts are excluded from the initial product. A bundled host-preflight diagnostic checks OS, architecture, CPU, memory, free disk space, virtualization availability, and WSL presence.

## Technology decisions

- .NET 10 LTS for the Windows agent.
- Microsoft.Extensions.Hosting.WindowsServices for Windows Service integration.
- Windows-native APIs for host metrics and service lifecycle.
- Docker/container tooling is optional and must be validated per Windows edition; the product must not assume Docker Desktop is a production server runtime.
- PostgreSQL and Supabase components are evaluated as separately deployed services, not embedded into the agent.
- Remote networking must use an audited encrypted overlay or mutually authenticated TLS design.

## Security boundaries

- Never accept arbitrary shell commands from an unauthenticated network.
- Separate customer operations from IT administrator operations.
- Require explicit authorization, least privilege and audit events for privileged actions.
- Store secrets using Windows-protected storage and avoid logging credentials.
- Sign releases and verify installer/update signatures.
- Updates must support staged rollout and rollback.


## Workload Ingress and REDRO Connect

The Control Plane remains an administrative surface. Public application traffic must use the separate `Redro.Server.WorkloadIngress` process, which binds only to an explicit loopback IP and routes only configured site slugs to loopback IP-literal upstreams. It does not route to the Control Plane, databases, arbitrary LAN hosts, or arbitrary ports.

The ingress is an early prototype with local JSON configuration. It does not yet include dashboard-managed sites, public tunnel lifecycle management, per-site authentication/rate limits, production observability, or WebSocket validation. Public exposure is not production-ready.

See [REDRO Connect remote access](REDRO-CONNECT-REMOTE-ACCESS.md) and [Workload Ingress setup](WORKLOAD-INGRESS.md).
