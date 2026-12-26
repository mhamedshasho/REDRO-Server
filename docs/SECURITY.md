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
- Least-privilege Windows service identities.
- Node signing keys protected with Windows DPAPI machine scope and stored under ProgramData with restrictive NTFS ACLs.
- Existing identity data that cannot be decrypted or parsed must fail closed; never silently generate a replacement identity.
- Secrets protected with Windows DPAPI or an appropriate OS-backed secret store.
- Signed installers and updates, integrity verification and rollback.
- Dependency and license inventory, vulnerability scanning and timely patching.
- No direct public exposure of database ports, remote desktop or administrative shells by default.

## Runtime isolation

- WSL distributions are per-Windows-user registrations; the managed distribution and Runtime Manager service must use the same dedicated service identity.
- Do not store service account passwords in source code, application settings, logs or package manifests.
- Apply least-privilege NTFS ACLs to runtime files and persistent customer data.
- The Runtime Manager must use fixed, allow-listed operations. It must not expose arbitrary command execution over the network.
- A Runtime Manager restart or upgrade must not stop or erase customer workloads.
- Offline packages must be hash-verified and, for production, signed by a trusted REDRO release key. Runtime Manager release provisioning must call `VerifySignedAsync`; the unsigned verifier is intended only for development fixtures and must not be used for production bundles.

## Remote operations

Remote PowerShell or terminal access is a high-risk capability. It must be disabled by default, available only to explicitly authorized IT roles, protected by strong authentication, scoped to approved nodes, time-limited where possible, and fully audited. Prefer typed, allow-listed operations for routine dashboard actions.

## Incident handling

The agent should collect diagnostic metadata without collecting passwords, tokens, private keys or customer application payloads. Customers must be able to inspect and export incident logs.

## Initial administrator authentication

The control plane uses ASP.NET Core cookie authentication with an HttpOnly, Secure, SameSite=Strict host-only cookie and an eight-hour non-sliding lifetime. Passwords are hashed with the ASP.NET Core Identity password hasher. The initial Owner account is provisioned only when the account table is empty. User roles are enforced server-side; the Owner can create Admin, Operator and Viewer accounts and disable non-Owner accounts.

Versioned API request bodies are capped before JSON processing, and telemetry fields and collection sizes are validated server-side. Login attempts are rate-limited per remote IP. Authentication and administrator account lifecycle events are written to the SQLite audit log. MFA, password recovery, complete session revocation, persistent protected Data Protection key management, and customer tenancy remain outstanding. This authentication work is an initial development foundation, not a production security certification.

Never put enrollment tokens, administrator passwords, database credentials or private keys in browser code. Do not expose a global administrator secret to the dashboard. HTTPS is mandatory for login and management endpoints.
