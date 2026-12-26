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
- [x] Signed heartbeat every 30 seconds with timestamp freshness and replay checks.
- [ ] Verify agent enrollment and heartbeat end-to-end on real Windows hosts.
- [ ] Per-node credential rotation and revocation.
- [x] HTTPS outbound enrollment and signed heartbeat requests.
- [ ] Reconnect with exponential backoff and jitter.
- [ ] Offline telemetry queue with retention limits.
- [ ] Dashboard availability independent from local workloads.

## Milestone 3 — Customer and IT dashboards
- [x] Initial authenticated node overview with status and latest CPU, memory, storage and network telemetry.
- [x] Responsive dashboard shell with sign-in, node details and automatic refresh.
- [x] Owner/Admin audit log view.
- [ ] Customer-safe status and routine controls.
- [x] Owner-only administrator account list, creation and disable controls.
- [ ] MFA and incident/support workflow.

## Milestone 4 — Workload services
- [ ] PostgreSQL deployment and administration.
- [ ] Authentication, REST and realtime components.
- [ ] Object storage.
- [ ] Application deployment and environment management.
- [ ] Backup, restore and restore verification.

## Milestone 5 — Runtime Manager and installer
- [x] Add Windows Runtime Manager service project.
- [x] Add WSL distribution enumeration and non-interactive readiness probe.
- [x] Add bounded process timeouts and safe argument handling.
- [ ] Implement dedicated service identity provisioning.
- [ ] Implement offline WSL/Ubuntu import and runtime registration.
- [ ] Implement Docker Engine and Compose installation in managed WSL.
- [ ] Implement signed offline package manifest and hash verification.
- [ ] Implement workload image import and service orchestration.
- [ ] Implement installer rollback and resumable state machine.
- [ ] Verify WSL startup after reboot without interactive sign-in on Windows 11 and supported Windows Server editions.

## Milestone 6 — Server Doctor and reliability
- [ ] Diagnostics and actionable explanations.
- [ ] Safe, allow-listed repair procedures.
- [ ] Approval gates for destructive actions.
- [ ] Recovery after Windows reboot and power restoration.
- [ ] UPS and Wake-on-LAN integration where hardware supports them.

## Release gates

No production release until security review, clean installation, upgrade, rollback, backup restoration, reconnect, power-loss recovery and long-duration workload tests pass on every supported Windows edition.

## Telemetry milestone update

The Windows agent now sends its collected host snapshot with each signed heartbeat. The control plane verifies the telemetry digest as part of the ECDSA signature, validates basic metric ranges and collection sizes, and stores the latest snapshot per node in SQLite. An authenticated node-detail endpoint exposes node status and latest telemetry. This is a latest-value store only; historical time-series retention, alerting, customer tenancy and dashboard visualization remain future work.

## Dashboard milestone update

The control plane serves a responsive browser dashboard from its own origin. The dashboard uses secure cookie sessions and antiforgery tokens, displays fleet counts and latest node telemetry, supports node detail inspection, and provides an audit-log view for Owner/Admin roles. The browser UI does not expose enrollment secrets or private node keys. HTTPS is required for login and management endpoints.

## Runtime Manager foundation update

A separate Windows Service project now probes the configured WSL distribution, distinguishes missing WSL from missing distributions and failed readiness checks, applies process timeouts, and avoids stopping customer workloads when the manager is stopped. The service identity must own the WSL distribution because WSL registrations are per Windows user. Offline provisioning and reboot-without-interactive-login validation remain open release gates.
