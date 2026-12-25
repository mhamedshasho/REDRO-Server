# REDRO Connect — Remote Access Architecture

## Goal

REDRO Connect gives a self-hosted REDRO Server a public HTTPS entry point without requiring the customer to buy a domain, configure router port forwarding, or have a public IPv4 address. The user's Windows host initiates an outbound encrypted tunnel to a relay provider. Remote clients connect to the relay, which forwards only approved application traffic through that tunnel to a local REDRO ingress.

This is a connectivity layer, not a replacement for the user's router, ISP, or internet connection. The host must be powered on and online. The relay must also be reachable.

## Address model

REDRO separates the stable local identity from the public endpoint:

- Local node: a generated node ID and the Windows computer name.
- Project/site slug: a validated path segment such as `our-website-khalil`.
- Public endpoint: a provider-issued HTTPS hostname, for example `https://<assigned-host>/<site-slug>`.
- Local endpoint: an internal loopback address reachable only by the tunnel connector.

The illustrative URL `https://khalil/our-website-khalil` is a LAN naming convention, not a globally routable internet address. A public URL must use a hostname that resolves on the public internet. REDRO must never imply that a computer name alone is globally reachable.

## Connection flow

1. The user enables Remote Access in the REDRO dashboard.
2. REDRO checks that a workload ingress exists and is bound to loopback; it must not tunnel the admin dashboard or raw database ports.
3. The user chooses a provider and reviews its limits and privacy terms.
4. The connector authenticates using a narrowly scoped, revocable credential. Credentials are stored using Windows DPAPI and are never returned to browser JavaScript or written to logs.
5. The connector creates an outbound TLS tunnel and reports its assigned public endpoint to the local control plane.
6. The public relay routes HTTPS requests to the tunnel. The local ingress validates the host/path, applies application authentication and rate limits, then forwards to the selected site/API.
7. The dashboard shows Connected, Reconnecting, Offline, or Error and displays the exact endpoint and last successful check.

The tunnel process must run as a managed Windows service, restart with bounded exponential backoff and jitter, and stop cleanly when disabled. Workloads continue locally when the relay or internet is unavailable.

## Provider strategy

### First integration candidate: Cloudflare Tunnel

Cloudflare Tunnel is the first provider adapter to evaluate because the connector makes outbound connections and does not require inbound router ports. REDRO should treat the provider as optional and replaceable.

There are two materially different operating modes:

- **Quick Tunnel:** useful for development and short demonstrations. It generates a temporary random `trycloudflare.com` hostname, has no stable hostname guarantee, and is not a production availability commitment. Do not use it as a permanent customer URL.
- **Named Tunnel:** intended for persistent deployments. It requires a Cloudflare account and a hostname/domain configured in Cloudflare. The domain can be one the user already owns; it is not included automatically by the tunnel.

A free account or free plan must not be described as unlimited, guaranteed, or contractually permanent. Provider terms, limits, and availability can change. REDRO must show the selected provider's current requirements before activation.

Official documentation: https://developers.cloudflare.com/cloudflare-one/connections/connect-networks/

### Future provider adapters

Keep the provider boundary generic so other tunnel/overlay providers or a REDRO-operated relay can be added. A REDRO-operated public relay is not free infrastructure: it needs always-on public compute, bandwidth, abuse handling, monitoring, and maintenance. Do not promise a permanent free REDRO hostname until that infrastructure exists and is funded.

## Required local ingress boundary

The current Control Plane is an administrative management API and dashboard, not a public application gateway. It is explicitly not production-ready for public exposure. REDRO Connect must not tunnel it as a shortcut.

Before enabling public traffic, implement a separate Workload Ingress with:

- Loopback-only listener; never bind application ingress to all interfaces by default.
- Explicit site-to-upstream routing table with validated hostnames and path prefixes.
- Per-site authentication, authorization, request size limits, rate limits, and access logs.
- Strict header normalization; do not trust arbitrary forwarded headers.
- No route to SQLite/PostgreSQL ports, Windows management APIs, RDP, PowerShell, or arbitrary local ports.
- A default-deny policy and a health endpoint that exposes no secrets or customer data.
- WebSocket support only when explicitly enabled for a site.
- Upload limits and timeouts to prevent resource exhaustion.
- Separate public-site credentials from dashboard administrator sessions.

The public relay should be able to reach only the dedicated ingress port. It must not gain a general-purpose route into the customer's LAN.

## Security requirements

- Outbound TLS 1.2+; validate provider certificates and reject invalid TLS.
- Use provider-issued, least-privilege, revocable tunnel credentials.
- Protect credentials with Windows DPAPI machine scope and restrictive NTFS ACLs.
- Never put tunnel credentials in URLs, source control, frontend code, command-line arguments, or logs.
- Require an authenticated Owner to enable, rotate, or revoke remote access.
- Show a clear public-exposure warning and require confirmation before activation.
- Log enable/disable, credential rotation, endpoint changes, provider errors, and access-policy changes.
- Support immediate disconnect and credential revocation.
- Do not enable remote shell, database access, or admin dashboard exposure through the tunnel.
- Add abuse controls and per-site request limits before public beta.

## Failure and privacy behavior

- If the internet, provider, or host is offline, public access is unavailable; local LAN access should continue.
- A powered-off host cannot serve requests.
- Provider infrastructure can observe connection metadata and, depending on the provider architecture, traffic metadata. REDRO must disclose the selected provider and link its privacy documentation.
- The user owns their application data. The relay is a transport path, not the primary database or storage location.

## Implementation status

This document defines the architecture and security boundary. The repository now contains an early Workload Ingress prototype that binds to loopback and forwards enabled site slugs to explicitly configured loopback IP-literal upstreams. It is not a production public gateway. A dashboard-managed site registry, tunnel lifecycle manager, provider credential flow, per-site authentication/rate limits, public access UI, and security review are still missing. Do not claim that remote hosting is implemented until those components are built, tested, and reviewed.
