# Development Roadmap

## Milestone 0 — Repository and build foundation
- [x] Define Windows-only initial scope.
- [x] Document product principles and security baseline.
- [x] Add agent solution and CI build.
- [x] Add unit tests.
- [ ] Add signed release packaging.

## Milestone 1 — Local Windows Agent
- [x] Windows Service lifecycle foundation.
- [x] Hardware, disk, OS and network health collection.
- [ ] Structured local logs and bounded diagnostic history.
- [ ] Health reporting and service self-monitoring.
- [x] No inbound remote command interface.

## Milestone 2 — Secure enrollment and connectivity
- [x] Persistent Windows node identity and protected signing key.
- [x] HTTPS enrollment API with one-time challenge proof and SQLite node registry.
- [x] Agent-side enrollment client and bootstrap-secret configuration.
- [x] Signed heartbeat with timestamp freshness and replay checks.
- [ ] Verify enrollment and heartbeat end-to-end on real Windows hosts.
- [ ] Per-node credential rotation and revocation.
- [ ] Reconnect with exponential backoff and jitter.
- [ ] Offline telemetry queue with retention limits.

## Milestone 3 — Customer and IT dashboards
- [x] Authenticated node overview and latest telemetry.
- [x] Responsive dashboard shell with sign-in and node details.
- [x] Owner/Admin audit log view.
- [ ] Customer-safe status and routine controls.
- [ ] MFA and incident/support workflow.

## Milestone 4 — Workload services
- [ ] PostgreSQL deployment and administration.
- [ ] Authentication, REST and realtime components.
- [ ] Object storage.
- [ ] Application deployment and environment management.
- [ ] Backup, restore and restore verification.

## Milestone 5 — Runtime Manager and provisioning
- [x] Add dedicated .NET Windows Runtime Manager service project.
- [x] Add WSL distribution enumeration and bounded readiness probe.
- [x] Add safe process invocation without arbitrary shell input.
- [x] Add offline package manifest schema and SHA-256 file verification.
- [x] Add durable provisioning journal with atomic replacement.
- [x] Add constrained provisioning stage transition graph.
- [x] Add pure preflight planner with service-identity readiness gate.
- [ ] Verify detached manifest signatures with a pinned release key.
- [ ] Implement Windows edition, virtualization and WSL capability detection.
- [ ] Implement dedicated service identity provisioning.
- [ ] Implement offline WSL/Ubuntu import under that identity.
- [ ] Implement Docker Engine and Compose installation from verified packages.
- [ ] Implement workload image import and persistent data layout.
- [ ] Implement rollback and resumable installation.
- [ ] Verify startup after reboot without interactive sign-in on Windows 11 and supported Windows Server editions.

## Milestone 6 — Server Doctor and reliability
- [ ] Diagnostics and actionable explanations.
- [ ] Safe, allow-listed repair procedures.
- [ ] Approval gates for destructive actions.
- [ ] Recovery after Windows reboot and power restoration.
- [ ] UPS and Wake-on-LAN integration where hardware supports them.

## Release gates

No production release until security review, clean installation, upgrade, rollback, backup restoration, reconnect, power-loss recovery and long-duration workload tests pass on every supported Windows edition.

## Runtime Manager security milestone update

The Runtime Manager now exposes a detached-manifest verification path using a trusted ECDSA P-256 public key supplied by deployment configuration. Signature verification covers the exact manifest bytes and runs before package hash and path checks; the existing unsigned verification method remains available for development fixtures only. Release provisioning must use `VerifySignedAsync` with a release key.

## Telemetry milestone update

The Windows agent sends its collected host snapshot with each signed heartbeat. The control plane verifies the telemetry digest as part of the ECDSA signature, validates basic metric ranges and collection sizes, and stores the latest snapshot per node in SQLite. Historical time-series retention, alerting and customer tenancy remain future work.

## Dashboard milestone update

The control plane serves a responsive browser dashboard with secure cookie sessions and antiforgery tokens, fleet counts, node detail inspection and an audit-log view for Owner/Admin roles.

## Runtime Manager foundation update

A separate Windows Service probes the configured WSL distribution, distinguishes missing WSL from missing distributions and failed readiness checks, applies process timeouts, and avoids stopping customer workloads when the manager is stopped. The distribution must be registered to the service identity.

## Provisioning foundation update

The Runtime Manager now includes a strict offline package manifest verifier, SHA-256 and exact-size checks, path traversal and reparse-point rejection, a durable atomic provisioning journal, a sequential state-transition graph and a pure preflight planner. Detached signature verification, host detection, service identity provisioning and actual WSL/Docker installation remain incomplete.
