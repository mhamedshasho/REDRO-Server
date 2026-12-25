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

The API validates the node ID and P-256 public-only key (private-key PEMs are rejected), rejects already enrolled IDs, and returns a random 256-bit challenge with a five-minute expiry. Requests are rate-limited per remote IP.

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

## Current limitations

- The agent does not yet call these endpoints automatically; client-side enrollment and secure heartbeat are the next integration step.
- The bootstrap token is a deployment-level enrollment gate. It is not a replacement for per-node authentication.
- Node listing and administrator APIs are intentionally absent until dashboard authentication, RBAC and audit logging exist.
- Challenge state is in memory. Restarting the control plane invalidates outstanding challenges, which is safe; devices can request new ones.
- The SQLite file and its parent directory must be protected by Windows ACLs and included in a tested backup policy.
- Enrollment must be performed over HTTPS. Do not disable this check for production.
