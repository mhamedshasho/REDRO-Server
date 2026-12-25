# Security Baseline

REDRO Server manages business infrastructure. Security controls are release requirements, not optional enhancements.

## Required controls

- TLS 1.2 or newer; prefer TLS 1.3 where supported.
- Device enrollment with unique per-node identity and revocable credentials.
- Mutual authentication for agent-to-control-plane connections.
- Short-lived access tokens and role-based authorization.
- Separate customer, installer and IT administrator roles.
- MFA for privileged accounts.
- Audit records for login, enrollment, configuration changes, remote actions, backup and restore.
- Least-privilege Windows service identity.
- Node signing keys are protected with Windows DPAPI machine scope and stored under `%ProgramData%\\REDRO\\Server Agent`.
- The node identity directory ACL grants access only to SYSTEM, local Administrators and the LocalService agent account.
- Existing identity data that cannot be decrypted or parsed must fail closed; never silently generate a replacement identity.
- Secrets protected with Windows DPAPI or an appropriate OS-backed secret store.
- Signed installers and updates, integrity verification and rollback.
- Dependency and license inventory, vulnerability scanning and timely patching.
- No direct public exposure of database ports, remote desktop or administrative shells by default.

## Remote operations

Remote PowerShell or terminal access is a high-risk capability. It must be disabled by default, available only to explicitly authorized IT roles, protected by strong authentication, scoped to approved nodes, time-limited where possible, and fully audited. Prefer typed, allow-listed operations for routine dashboard actions.

## Incident handling

The agent should collect diagnostic metadata without collecting passwords, tokens, private keys or customer application payloads. Customers must be able to inspect and export incident logs.

## Windows 10

Windows 10 standard support ended on October 14, 2025. Do not label an unpatched Windows 10 host secure. Installation should display its support and patch status and may block production enrollment according to the deployment policy.
