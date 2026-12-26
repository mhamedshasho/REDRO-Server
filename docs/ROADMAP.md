# Development Roadmap

## Milestone 0 — Repository and build foundation
- [x] Define Windows-only initial scope.
- [x] Document product principles and security baseline.
- [x] Add agent solution and CI build.
- [x] Add unit tests.
- [x] Add self-contained Windows x64 technician payload builder with runtime-specific restore and SHA-256 manifest.
- [x] Add Windows host compatibility preflight and include it in the technician payload.
- [x] Configure Control Plane and Workload Ingress for Windows Service hosting.
- [ ] Build and sign the one-click technician installer (service identities, HTTPS, firewall, first-run wizard, upgrade and rollback).

## Milestone 1 — Local Windows Agent
- [x] Windows Service lifecycle foundation.
- [x] Hardware, disk, OS and network health collection.
- [ ] Structured local logs and bounded diagnostic history.
- Health reporting and service self-monitoring.
- No inbound remote command interface.

## Milestone 2 — Secure enrollment and connectivity
- [x] Persistent Windows node identity and protected signing key.
- [x] HTTPS enrollment API with one-time challenge proof and SQLite node registry.
- [x] Agent-side enrollment client and bootstrap-secret configuration.
- [x] Signed heartbeat every 30 seconds with timestamp freshness and replay checks.
- [ ] Verify agent enrollment and heartbeat end-to-end on real Windows hosts.
- [ ] Per-node credential rotation and revocation.
- [x] HTTPS outbound enrollment and signed heartbeat requests.
- [ ] Reconnect with exponential backoff and jitter.
- Offline telemetry queue with retention limits.
- Dashboard availability independent from local workloads.

## Milestone 3 — Customer and IT dashboards
- [x] Initial authenticated node overview with status and latest CPU, memory, storage and network telemetry.
- [x] Responsive dashboard shell with sign-in, node details and automatic refresh.
- [x] Owner/Admin audit log view.
- [ ] Customer-safe status and routine controls.
- [x] Owner-only administrator account list, creation and disable controls.
- [ ] MFA and incident/support workflow.

## Milestone 4 — Workload services
- PostgreSQL deployment and administration.
- Authentication, REST and realtime components.
- Object storage.
- Application deployment and environment management.
- Backup, restore and restore verification.

## Milestone 5 — Server Doctor and reliability
- Diagnostics and actionable explanations.
- Safe, allow-listed repair procedures.
- Approval gates for destructive actions.
- Recovery after Windows reboot and power restoration.
- UPS and Wake-on-LAN integration where hardware supports them.

## Release gates

No production release until security review, clean installation, upgrade, rollback, backup restoration, reconnect, power-loss recovery and long-duration workload tests pass on supported Windows versions.


## Telemetry milestone update

The Windows agent now sends its collected host snapshot with each signed heartbeat. The control plane verifies the telemetry digest as part of the ECDSA signature, validates basic metric ranges and collection sizes, and stores the latest snapshot per node in SQLite. An authenticated `GET /api/v1/nodes/{nodeId}` endpoint exposes node status and latest telemetry. This is a latest-value store only; historical time-series retention, alerting, customer tenancy and dashboard visualization remain future work.


## Dashboard milestone update

The control plane now serves a responsive browser dashboard from its own origin. The dashboard uses the existing secure cookie session and antiforgery token flow, displays fleet counts and latest node telemetry, supports node detail inspection, and provides an audit-log view for Owner/Admin roles. Dashboard JavaScript syntax is checked in CI. The browser UI does not expose enrollment secrets or private node keys. It requires HTTPS because the management API and authentication cookies enforce secure transport.



### Hosted sites dashboard update

The Control Plane now includes a Hosted sites view for Owner/Admin users. It can add, enable, disable and remove local site definitions. Mutations require the existing authenticated session and antiforgery token, pass the admin rate limiter, and write an audit event. Site definitions are atomically written to a separately configured shared JSON file (`REDRO_INGRESS_CONFIG_PATH`); Workload Ingress watches that file and reloads the managed collection independently of manually configured appsettings entries. The file stores only the bearer-token environment-variable name, never the secret value. The shared path must be absolute and protected by Windows filesystem permissions. An Owner-only Remote access view now documents customer-owned Cloudflare setup and securely stores/removes the supplied Tunnel token using Windows DPAPI machine protection and restrictive ACLs. This remains credential onboarding only; no tunnel is started and no public exposure is enabled.

## Milestone 6 — REDRO Connect remote access (prototype foundation)

- [x] Add an isolated loopback-only Workload Ingress prototype with explicit site slugs and loopback-only upstream validation; never expose the admin Control Plane or database ports.
- [ ] Persist a managed site registry with Owner-only CRUD, validated slugs, host/path routing and explicit upstream allow-list (current prototype reads local configuration only).
- [ ] Define a provider-neutral tunnel lifecycle interface (connect, status, disconnect, rotate credential).
- [ ] Prototype Cloudflare Quick Tunnel for temporary developer demos only; label its generated hostname as ephemeral.
- [ ] Add named-tunnel onboarding for customers who already have a domain/hostname configured with the provider.
- [x] Protect the saved customer Tunnel token with Windows DPAPI machine protection and restrictive ACLs; add token replacement/removal controls. Cloudflare-side revocation remains the account owner's responsibility.
- [x] Add authenticated Owner/Admin dashboard controls for local site configuration with CSRF validation, rate limiting and audit events.
- [x] Add Owner-only Cloudflare Tunnel onboarding UI and token status/save/remove API; never return or audit-log the token.
- [ ] Implement the cloudflared process manager, pinned Windows binary packaging, start/stop/reconnect lifecycle and live health status.
- [x] Store dashboard-managed site metadata in an atomically replaced shared JSON file; reload the ingress site's collection without mixing it with manual appsettings entries.
- [x] Add Protected API bearer authentication, read-only public mode, per-site request limits, body-size limits, forwarded-header filtering and privacy-conscious access logs.
- [ ] Add upload policy, per-customer identity, robust timeout controls and a customer-facing access-log view.
- [ ] Test reconnect, provider outage, host reboot, credential revocation, path isolation and denial of access to local management ports.
- [ ] Complete an external security review before any public beta.

**Release constraint:** Remote Access remains disabled and must not be represented as available until the Workload Ingress and security gates above are complete. Quick Tunnel is not a permanent free-hostname solution. A REDRO-operated relay is a separate future project requiring funded public infrastructure.
