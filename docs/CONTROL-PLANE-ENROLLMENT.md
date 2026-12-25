# Control Plane Enrollment and Administration

The control-plane service implements device enrollment, signed heartbeats, and an initial administrator API. It does not expose remote shell, database administration, or arbitrary command execution.

## Runtime configuration

Required for first-time administrator setup:

- `REDRO_BOOTSTRAP_ADMIN_USERNAME`: 3-32 characters, letters, digits, dot, underscore or hyphen.
- `REDRO_BOOTSTRAP_ADMIN_PASSWORD`: 14-256 characters. Supply a unique password through the deployment secret store.

The initial Owner account is created only when the administrator database contains no accounts. Changing these environment variables later does not reset or replace the Owner password.

Required for device enrollment:

- `REDRO_ENROLLMENT_TOKEN`: bootstrap secret used to authorize challenge creation; at least 32 characters. Protect it as a deployment secret and rotate it after provisioning.

Optional:

- `REDRO_CONTROL_PLANE_DB`: SQLite database path. Defaults to `data/redro-control-plane.db` under the application content root.

Generate an enrollment token in PowerShell:

```powershell
$env:REDRO_ENROLLMENT_TOKEN = [Convert]::ToBase64String(
    [Security.Cryptography.RandomNumberGenerator]::GetBytes(48)
)
```

Configure Kestrel with a valid HTTPS certificate before accepting traffic. Enrollment, login and administration endpoints require HTTPS. Do not expose the service directly to the public internet without a hardened TLS endpoint, firewall policy, secret management and operational monitoring.

## Administrator authentication

### Bootstrap owner

Set the two bootstrap variables before the first start:

```powershell
$env:REDRO_BOOTSTRAP_ADMIN_USERNAME = "redro-owner"
$env:REDRO_BOOTSTRAP_ADMIN_PASSWORD = "<unique-14-character-or-longer-secret>"
```

This example shows variable names only; do not use the placeholder as a real password. Avoid storing production credentials in scripts, command history or source control. The bootstrap process creates one Owner only if no administrator accounts exist.

Passwords are hashed with the ASP.NET Core Identity password hasher. Plaintext passwords are not stored. There is no public registration endpoint.

### Login and session

- `POST /api/v1/auth/login` — JSON body `{"username":"...","password":"..."}`; HTTPS required.
- `GET /api/v1/auth/me` — returns the authenticated user ID, username and role.
- `POST /api/v1/auth/logout` — ends the current session.

Successful login issues an eight-hour, non-sliding authentication cookie named `__Host-REDRO.Auth`. It is HttpOnly, Secure, SameSite=Strict, host-only and scoped to `/`. Login is rate-limited to five attempts per remote IP per 15-minute window. Authentication failures return a generic response and are recorded in the audit log without recording passwords.

The cookie is a browser session credential. Do not copy it into application code or expose it to JavaScript. HTTPS is mandatory. The dashboard must not disable browser cookie protections or enable permissive cross-origin credential sharing. State-changing cookie-authenticated requests also require an antiforgery request token in the `X-CSRF-TOKEN` header. First call `GET /api/v1/auth/csrf`, retain the returned request token in page memory, and send it with login, logout, account creation and account-disable requests. The paired antiforgery cookie is HttpOnly, Secure and SameSite=Strict; do not read it from JavaScript.

### Roles and user administration

- **Owner:** can view nodes, manage administrator accounts and inspect audit history.
- **Admin:** can view nodes and inspect audit history.
- **Operator:** can view nodes.
- **Viewer:** can view nodes.

Only the Owner can create Admin, Operator or Viewer accounts, and disable non-Owner accounts:

- `GET /api/v1/admin/users`
- `POST /api/v1/admin/users` with `{"username":"...","password":"...","role":"Operator"}`
- `POST /api/v1/admin/users/{userId}/disable`

New account passwords must be 14-256 characters. Usernames are 3-32 characters and limited to letters, digits, dot, underscore and hyphen. The Owner role cannot be assigned through the user-creation API or disabled through the disable endpoint.

Audit history is available to Owner and Admin roles:

- `GET /api/v1/admin/audit?limit=100`

Login successes/failures, logout, bootstrap owner creation, account creation and account disabling are recorded in SQLite. Audit history currently has no retention/export UI and the application does not yet support MFA or password recovery. Cookie principals are revalidated against the SQLite account record on each request, so disabling an account or changing its role invalidates its existing cookie on the next request.

## Device enrollment

### Health

`GET /healthz`

Returns a minimal service health response.

### Create an enrollment challenge

`POST /api/v1/enrollment/challenge`

Headers:

- `X-REDRO-Enrollment-Token: <bootstrap-secret>`
- `Content-Type: application/json`

Body:

```json
{
  "nodeId": "32-character-guid-without-hyphens",
  "publicKeyPem": "-----BEGIN PUBLIC KEY-----\\n...\\n-----END PUBLIC KEY-----"
}
```

The API validates the node ID and P-256 public-only key (private-key PEMs are rejected), then returns a random 256-bit challenge with a five-minute expiry. Re-enrollment is accepted only when the submitted public key exactly matches the key already registered for that node ID; a different key is rejected. Requests are rate-limited per remote IP.

### Complete enrollment

`POST /api/v1/enrollment/complete`

Body:

```json
{
  "challengeId": "returned-challenge-id",
  "signatureBase64": "ECDSA-SHA256-signature-over-decoded-challenge"
}
```

The node signs the decoded challenge with its DPAPI-protected private key. The server verifies the signature against the public key submitted with the challenge, consumes the challenge once, and stores the node ID and public key in SQLite.

## Configure the Windows Agent

Set these variables for the Windows service through the deployment process:

- `REDRO_CONTROL_PLANE_URL`: HTTPS origin of the control plane, for example `https://control.example.com` (no API path).
- `REDRO_ENROLLMENT_TOKEN`: the same enrollment bootstrap secret configured on the control plane.

An already-enrolled agent first attempts a signed heartbeat using its node key. Only an unregistered node needs the bootstrap token to request a fresh challenge and prove possession of its DPAPI-protected key. After enrollment, the agent sends signed heartbeats every 30 seconds without transmitting the bootstrap token.

Process-scoped variables in an interactive PowerShell window are not inherited by an already-running Windows service. Configure service environment securely through deployment and restart the service. Machine-level environment variables are readable by local administrators and are a development-stage configuration approach, not a hardened production secret store.

## Signed health telemetry

Every agent heartbeat includes a health snapshot. The agent serializes the snapshot using the web JSON defaults, hashes the serialized bytes with SHA-256, and signs this canonical message with its node private key:

`{nodeId}|{timestampUnixSeconds}|{nonce}|{uppercase-hex-sha256-of-telemetry-json}`

The API deserializes the telemetry contract, reserializes it using the same JSON defaults, verifies the digest as part of the ECDSA signature, and rejects stale snapshots, invalid ranges, oversized interface/disk collections and malformed values. Heartbeats update last-seen status and replace the node's latest telemetry row in SQLite. The API does not accept unsigned metrics.

Telemetry fields include machine name, Windows/OS identity, agent version, uptime, elevation state, CPU and memory percentages, total/available memory, disk capacity/free space and network-interface counters. CPU and memory values may be null when the platform collector cannot obtain them.

## Node detail

`GET /api/v1/nodes/{nodeId}`

Requires an authenticated administrator cookie. Returns the node's enrollment/last-seen status and the most recently stored telemetry snapshot, including the server receive timestamp. A node with no heartbeat yet returns a null telemetry value.

## Node overview

`GET /api/v1/nodes`

Requires an authenticated administrator cookie. The endpoint returns node IDs, enrollment times, last-seen timestamps and derived status (`online` within 90 seconds, otherwise `offline`; nodes without a heartbeat are `never_connected`). Public keys are never included in the response.

## Current limitations

- Administrator login uses an eight-hour secure cookie and PBKDF2 password hashing. MFA, password reset/change flows, session revocation, recovery codes and customer-level tenancy are not implemented.
- The initial Owner bootstrap credentials are read from environment configuration only when the administrator table is empty. Protect the deployment environment and SQLite database.
- Role checks are enforced server-side. The browser must not receive database credentials, node private keys, enrollment bootstrap tokens or any global administrator secret.
- Enrollment challenge state remains in memory, so a control-plane restart invalidates pending challenges safely. Heartbeat nonces are stored in SQLite with a short expiry, so replay protection survives process restarts. Heartbeat timestamps are checked against a two-minute window.
- The SQLite file and its parent directory must be protected by Windows ACLs and included in a tested backup policy.
- Forwarded-header trust is not configured. Until trusted proxy configuration is implemented, use direct HTTPS to Kestrel or TLS passthrough; do not trust arbitrary forwarded scheme or client-IP headers.
- This is an early development implementation, not a production security certification. Do not expose it publicly before independent security review, MFA, persistent protected Data Protection keys, CSRF validation for state-changing browser actions, dependency vulnerability remediation and Windows deployment testing.
