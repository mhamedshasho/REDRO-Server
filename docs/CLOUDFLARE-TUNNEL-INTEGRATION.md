# REDRO Connect — Cloudflare Tunnel Integration Contract

## Decision

The Windows installer will ship the Cloudflare `cloudflared` connector as a separate, pinned third-party executable alongside REDRO Server. It is not a Cloudflare API client secret and must not be compiled into the REDRO application binary.

For the first supported release, use a **remotely-managed Cloudflare Tunnel** and a user-supplied **Tunnel token**. The owner creates the tunnel in their own Cloudflare account, configures its public hostname to forward to REDRO Workload Ingress at `http://127.0.0.1:5088`, then pastes the tunnel token into REDRO setup. The public app URL uses the Workload Ingress path form `https://your-hostname/s/{site-slug}/` until hostname-to-site mapping is implemented.

The public hostname forwards requests to Workload Ingress; the existing `/s/{slug}/{**path}` route continues to select the explicitly configured local site. Do not expose the Control Plane listener or database through the tunnel.

## Credential separation

These credentials are different and must never be conflated:

- **Tunnel token**: runtime credential for one remotely-managed tunnel. REDRO needs this to start the connector. Treat it as a high-value secret: Cloudflare documents that anyone possessing it can run that tunnel.
- **Cloudflare API token**: management credential used to create/delete tunnels, read tunnel tokens, and edit DNS/configuration. It is not needed by the runtime connector once a tunnel exists. Never embed an API token in the EXE, installer, source code, logs, or default configuration.

MVP does not ask for a Cloudflare API token. Tunnel creation and hostname routing are configured in the user's Cloudflare dashboard. Automated provisioning can be a later opt-in feature with a narrowly scoped, short-lived credential or an OAuth-based authorization flow; it must not require a shared REDRO-owned account token.

## Installer and runtime responsibilities

1. Pin a supported `cloudflared` Windows x64 release in the build/release pipeline.
2. Package `cloudflared.exe` beside the REDRO service binaries in the installer payload. Record its upstream version, SHA-256, source URL, and applicable license/notice. Verify the hash during packaging; do not download an unpinned `latest` binary on end-user machines.
3. REDRO Connect owns connector lifecycle: validate configuration, start/stop the connector, monitor exit/health, restart with bounded backoff, and report status in the dashboard.
4. Prefer `cloudflared`'s token-file option (supported by current Cloudflare releases) rather than putting the token in command-line arguments or process environment where practical.
5. Store the token in a dedicated ProgramData location protected by Windows ACLs for the REDRO service identity and Administrators. Use Windows DPAPI for at-rest protection where compatible with the service identity. Never return the token from an API or render it back into the dashboard.
6. Support disconnect, token replacement/rotation, and removal. On disconnect, stop the connector and delete the locally stored credential; explain that tunnel-side revocation/rotation is controlled by the Cloudflare account owner.
7. Keep the connector disabled until the owner explicitly completes setup. Local/LAN hosting must continue working without Cloudflare or internet access.

## Initial setup UX

- Explain that the owner needs a Cloudflare account, a hostname/domain configured in that account, and a remotely-managed Tunnel.
- Ask the owner to create the tunnel in Cloudflare and configure its public hostname to point to `http://127.0.0.1:5088`.
- Accept the **Tunnel token only** in a password-style field. Validate basic structure without logging or echoing it.
- Save it securely, start the connector, and show connected/disconnected/error status without exposing credentials.
- Provide a copyable local diagnostic bundle with secrets, headers, raw request paths, and visitor addresses excluded.

## Current implementation status

The Control Plane now includes an Owner-only Remote Access dashboard view and credential endpoints:

- `GET /api/v1/admin/cloudflare-tunnel` reports whether a token is configured without returning it.
- `PUT /api/v1/admin/cloudflare-tunnel` accepts the customer's Tunnel token over the authenticated HTTPS Control Plane API, validates its basic shape, and stores it encrypted with Windows DPAPI machine scope.
- `DELETE /api/v1/admin/cloudflare-tunnel` removes the saved credential.
- The credential directory is restricted with Windows ACLs to SYSTEM, local Administrators, and the identity running the REDRO Control Plane process.
- Credential changes are recorded in the administrator audit log without including the token.

**Important:** this is the credential setup foundation only. The Control Plane deliberately reports `connectorImplemented: false`; it does not yet launch `cloudflared.exe`, establish the tunnel, or monitor connection health. Saving a token does not enable public access. The connector process manager, pinned binary packaging, and end-to-end Windows tests remain required before the feature can be called connected or production-ready.

## Security boundaries

- Never route the tunnel to the Control Plane, SQLite files, arbitrary filesystem paths, arbitrary LAN destinations, or unconfigured ports.
- Workload Ingress remains loopback-only and retains its site allow-list, access mode, bearer authentication, body limit, and rate limits.
- Public read-only sites must remain read-only. Protected APIs require their per-site bearer token; the Cloudflare Tunnel token is not an application-user credential.
- Do not enable public access automatically when a site is added. Require a separate owner action and clear warning.
- Do not log tunnel tokens, API tokens, Authorization headers, or full secret-bearing command lines.
- Treat tunnel token rotation and revocation as security-sensitive operations and document the effect on active connectors.

## Explicit non-goals for the first integration

- No shared REDRO Cloudflare account or shared tunnel token.
- No Cloudflare API token embedded in the product.
- No automatic domain purchase or promise of a free permanent hostname.
- No public relay operated by REDRO.
- No claim of production readiness until Windows service lifecycle, credential storage, tunnel routing, failure recovery, and security tests pass.

## Validation required before release

- Installer contains the pinned connector and verifies its expected hash.
- Setup accepts a tunnel token without exposing it in logs, API responses, process arguments, or dashboard HTML.
- Service starts the connector after explicit opt-in and stops it cleanly.
- Connector reconnects after temporary network loss and reports unhealthy state accurately.
- Invalid/revoked token produces a safe actionable error without leaking the token.
- Only the configured Workload Ingress listener is reachable through the tunnel; Control Plane remains inaccessible.
- Local sites continue to work when the tunnel is disconnected or Cloudflare is unavailable.
- Token replacement, disconnect, uninstall, and data cleanup are covered by tests.

## Official references

- Cloudflare Tunnel setup: https://developers.cloudflare.com/tunnel/get-started/
- Tunnel tokens and rotation: https://developers.cloudflare.com/tunnel/reference/tunnel-tokens/
- Tunnel run parameters, including token-file: https://developers.cloudflare.com/tunnel/reference/run-parameters/
