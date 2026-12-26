# REDRO Server

**A Windows-first, self-hosted server management platform for developers and businesses.**

REDRO Server turns supported Windows 11 and Windows Server 2022/2025 machines into manageable self-hosted server platforms. Customers use one dashboard to manage projects, services, data and applications.

 > **Project status:** Early development. The repository includes a Windows monitoring agent, Windows Service hosting for the Control Plane and Workload Ingress, persistent node identity, HTTPS enrollment API, signed heartbeat telemetry, SQLite node registry, authenticated dashboard, administrator roles, audit events, managed hosted-site configuration, and customer-owned Cloudflare credential onboarding. The technician payload is self-contained and includes a Windows host preflight diagnostic. The signed one-click installer and Linux workload runtime are not yet complete. This prototype is not production-ready and must not be exposed to the public internet.

## Product principles

- **Self-hosted first:** customer workloads and data remain on customer-controlled machines.
- **No REDRO usage quotas:** no artificial limits on projects, users, databases, API calls or runtime. Actual capacity is determined by hardware, network conditions and configured safety controls.
- **Optional paid infrastructure:** external VPS, relay, domains, backup storage, email and SMS providers may be used, but are not mandatory.
- **Dashboard-first operations:** customers should not need a command line for routine tasks.
- **IT-controlled advanced operations:** privileged actions require explicit authorization, audit records and safe recovery procedures.
- **Recoverable by design:** automatic service recovery, verified backups, clear incidents and documented manual recovery.
- **Open integration:** prefer maintained open-source components and audit each dependency's license, security posture and support status.

## Supported hosts

- Windows 11 (primary target).
- Windows 10 22H2, subject to edition, patch level and security assessment.
- Windows 7 and Linux are outside the initial scope.

Windows 10 standard support ended on October 14, 2025. Production deployments must assess available Extended Security Updates or another supported security arrangement. An unpatched host must not be represented as secure.

## Planned capabilities

1. Windows Server Agent running as a Windows Service.
2. Hardware, disk, memory, CPU and network health collection in the Windows agent (initial implementation).
3. Secure device enrollment and signed telemetry heartbeats (initial implementation).
4. Cookie-based administrator login, bootstrap owner provisioning, role checks and audit events (initial implementation; MFA and password recovery remain outstanding).
5. Central dashboard for multiple customer nodes.
6. Customer and IT-administrator permission separation.
7. PostgreSQL-based backend services, REST, realtime and object storage.
8. Application deployment and lifecycle management.
9. Server Doctor diagnostics, approved repair actions and incident reporting.
10. Automated backups, restore testing and disaster recovery.
11. Offline-aware dashboard behavior and reconnect handling.

## Remote access and public hosting

REDRO Connect is the planned outbound-tunnel layer for exposing approved customer websites and APIs over HTTPS without router port forwarding or a mandatory purchased domain. The first provider candidate is Cloudflare Tunnel, with Quick Tunnel limited to temporary demos and named tunnels requiring a configured hostname. The current Control Plane is an administrative dashboard and must not be exposed through a public tunnel. An isolated loopback-only Workload Ingress prototype now routes explicitly enabled site slugs to configured loopback upstreams. The authenticated Control Plane dashboard can manage those local site definitions through an atomic shared configuration file. An Owner-only Remote access view now guides each customer through creating a Tunnel in their own Cloudflare account and securely saves the customer-supplied Tunnel token using Windows DPAPI and restrictive filesystem ACLs. The connector process manager, pinned cloudflared packaging, connection monitoring, and production security tests are not implemented yet; saving a token does not start a tunnel or enable public access. See [REDRO Connect architecture](docs/REDRO-CONNECT-REMOTE-ACCESS.md) and [Workload Ingress setup](docs/WORKLOAD-INGRESS.md).

## Repository layout

```text
src/
  Redro.Server.Agent/       Windows service agent
  Redro.Server.ControlPlane/ Enrollment API and node registry
tests/
  Redro.Server.Agent.Tests/ Agent and enrollment unit tests
docs/
  ARCHITECTURE.md
  CONTROL-PLANE-ENROLLMENT.md
  SECURITY.md
  ROADMAP.md
.github/
  workflows/
```

## Field installation

The intended workflow is technician-led: prepare one offline USB/external-drive kit, visit the customer, run REDRO Setup as Administrator, and finish configuration in the dashboard. Customers should not need developer tools or terminal commands.

A self-contained Windows x64 payload builder and host preflight diagnostic are now available:

```powershell
.\scripts\prepare-technician-kit.ps1
```

It creates `artifacts\technician-kit` with Control Plane, Workload Ingress, Agent, Windows host preflight, SHA-256 verification, and a manifest covering every package file. **This is a prepared payload, not the finished one-click installer.** Service account provisioning, HTTPS certificates, firewall policy, WSL2 runtime proof, upgrade/rollback, and the first-run wizard are still release requirements. See [Field Setup](docs/FIELD-SETUP.md) and the [Windows Runtime Plan](docs/WINDOWS-RUNTIME-PLAN.md).

## Development

Development prerequisites:
- Windows 11 x64, Windows Server 2022, or Windows Server 2025 x64.
- .NET 10 SDK to restore, build and run the test suite.
- PowerShell 7 or Windows PowerShell 5.1 for administration scripts.

Runtime prerequisites for the current framework-dependent builds:
- Install the .NET 10 ASP.NET Core Runtime (the .NET 10 SDK also includes the runtime) on the Windows host.
- No separate SQLite server or database installation is required; the current Control Plane uses an embedded SQLite file.
- Node.js and Docker are not required to run the current server processes.
- A future signed self-contained Windows installer is planned so end users will not need to install .NET separately; that installer is not available yet.

Build:

```powershell
dotnet restore .\REDRO.Server.sln
dotnet build .\REDRO.Server.sln --configuration Release
dotnet test .\REDRO.Server.sln --configuration Release
```

Run the agent interactively during development:

```powershell
dotnet run --project .\src\Redro.Server.Agent
```

The agent collects local health, creates a persistent Windows-protected node identity, and sends a signed heartbeat with the current telemetry snapshot. The Control Plane verifies enrollment challenges, heartbeat signatures, timestamps and replay protection; it persists node identity, last-seen status and the latest telemetry snapshot in SQLite. The browser dashboard supports secure cookie authentication, bootstrap Owner setup, Owner/Admin/Operator/Viewer roles, node overview/detail, audit logs, hosted-site configuration and Cloudflare Tunnel credential onboarding. MFA, password recovery, customer tenancy, full database provisioning, the WSL2 workload runtime, and automatic repairs are not yet implemented.

## Safety

Do not publish secrets, customer data, private keys, access tokens, database credentials or real server addresses in this repository. Do not expose management interfaces directly to the public internet. Remote administration must use authenticated, encrypted, least-privilege channels with audit logging.

## License

A repository license has not yet been selected. Third-party components will retain their own licenses. Do not assume this project grants redistribution or commercial-use rights until a project license is added.
