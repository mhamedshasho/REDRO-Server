# Control Plane Enrollment API

The first control-plane service implements device enrollment only. It does not expose remote shell, database administration, or arbitrary command execution.

## Runtime configuration

Required environment variable:

- `REDRO_ENROLLMENT_TOKEN`: bootstrap secret used to authorize challenge creation; protect it as a long-lived deployment secret and rotate it after provisioning. It must contain at least 32 characters. Keep it in the deployment secret store; never commit it or put it in logs.

Optional environment variable:

- `REDRO_CONTROL_PLANE_DB`: SQLite database path. Defaults to `data/redro-control-plane.db` under the application content root.

Generate a bootstrap token in PowerShell:

```powershell
$env:REDRO_ENROLLMENT_TOKEN = [Convert]::ToBase64String(
    [Security.Cryptography.RandomNumberGenerator]::GetBytes(48)
)
```

Configure Kestrel with a valid HTTPS certificate before accepting enrollment traffic. The enrollment endpoints reject non-HTTPS requests. Do not expose the service directly to the public internet without a hardened TLS endpoint, firewall policy, secret management and operational monitoring.

## Endpoints

### Health

`GET /healthz`

Returns a minimal service health response. It does not reveal registered node details.

### Create an enrollment challenge

`POST /api/v1/enrollment/challenge`

Headers:

- `X-REDRO-Enrollment-Token: <bootstrap-secret>`
- `Content-Type: application/json`

Body:

```json
{
  "nodeId": "32-character-guid-without-hyphens",
  "publicKeyPem": "-----BEGIN PUBLIC KEY-----\n...\n-----END PUBLIC KEY-----"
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

Set these machine-level environment variables before starting the Windows service:

- `REDRO_CONTROL_PLANE_URL`: HTTPS origin of the control plane, for example `https://control.example.com` (do not include an API path).
- `REDRO_ENROLLMENT_TOKEN`: the same bootstrap secret configured on the control plane.

At startup, an already-enrolled agent first attempts a signed heartbeat using its node key. Only an unregistered node needs the bootstrap token to request a fresh challenge and prove possession of its DPAPI-protected key. After enrollment, the agent sends signed heartbeats every 30 seconds without transmitting the bootstrap token. A failed enrollment or heartbeat does not stop local monitoring; the worker retries on its next cycle.

Example for a temporary development session (not a production secret-storage method):

```powershell
$env:REDRO_CONTROL_PLANE_URL = "https://control.example.com"
$env:REDRO_ENROLLMENT_TOKEN = "<bootstrap-secret>"
```

For a Windows Service, process-scoped variables in an interactive PowerShell window are not inherited by the already-running service. Configure service environment securely through your deployment process and restart the service. Avoid putting the bootstrap token in scripts, command-line arguments, source control, or logs. Machine-level environment variables are readable by local administrators and should be treated as a development-stage configuration approach, not a hardened production secret store.

## Read-only node overview API

`GET /api/v1/nodes`

Requires HTTPS and the `X-REDRO-Admin-Token` header. Configure `REDRO_ADMIN_TOKEN` with a randomly generated secret of at least 32 characters. The endpoint returns node IDs, enrollment times, last-seen timestamps and derived status (`online` within 90 seconds, otherwise `offline`; nodes without a heartbeat are `never_connected`). Public keys are never included in the response. Requests are rate-limited per remote IP.

Generate an admin token in PowerShell:

```powershell
$env:REDRO_ADMIN_TOKEN = [Convert]::ToBase64String(
    [Security.Cryptography.RandomNumberGenerator]::GetBytes(48)
)
```

This is a temporary shared-secret administrator gate, not a complete user identity system. Do not expose it to browsers or distribute it to customers. A proper authenticated dashboard with roles, MFA and audit logging is still required before public deployment.

## Current limitations

- The agent performs enrollment and signed heartbeats when the HTTPS URL and bootstrap token are configured.
- The bootstrap token is a shared deployment-level enrollment gate. It is not a replacement for per-node authentication. Existing nodes do not need it for routine heartbeats, so the token can be rotated after the provisioning window.
- The node overview endpoint uses a single configured administrator secret. User accounts, RBAC, MFA, audit logs and a browser dashboard are not implemented.
- Enrollment challenge state remains in memory, so a control-plane restart invalidates pending challenges safely. Heartbeat nonces are stored in SQLite with a short expiry, so replay protection survives process restarts. Heartbeat timestamps are also checked against a two-minute window, and requests are rate-limited per remote IP.
- The SQLite file and its parent directory must be protected by Windows ACLs and included in a tested backup policy.
- Enrollment must be performed over HTTPS. Do not disable this check for production.
