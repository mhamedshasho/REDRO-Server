# REDRO Workload Ingress (prototype)

## Purpose

Workload Ingress is a separate HTTP process for explicitly published websites and APIs. It is intentionally separate from the REDRO Control Plane. It listens on loopback only and forwards requests only to configured loopback IP addresses and ports.

It does not expose the admin dashboard, database, Windows services, arbitrary LAN hosts, or arbitrary ports.

## Build and run

From the repository root on a machine with the .NET 10 SDK:

```powershell
dotnet build .\src\Redro.Server.WorkloadIngress\Redro.Server.WorkloadIngress.csproj -c Release
dotnet run --project .\src\Redro.Server.WorkloadIngress\Redro.Server.WorkloadIngress.csproj
```

Default listener: `http://127.0.0.1:5088`

Health check: `http://127.0.0.1:5088/healthz`

The process refuses to start if the configured listener is not an explicit loopback IP address. Do not change it to `0.0.0.0`, a LAN address, or a public interface.

## Publish one local site

Edit `src/Redro.Server.WorkloadIngress/appsettings.json` and configure a site entry:

```json
{
  "Slug": "our-website-khalil",
  "UpstreamBaseUrl": "http://127.0.0.1:3000",
  "Enabled": true
}
```

The upstream application must already be running on that local port. Only IP-literal loopback addresses (`127.0.0.1` or `::1`) and non-privileged ports are accepted. Hostnames, external addresses, LAN addresses, HTTPS upstreams, embedded credentials, and upstream base paths are rejected.

The public-facing local route becomes:

```
http://127.0.0.1:5088/s/our-website-khalil/
```

All routes are disabled by default in the sample configuration. Change the slug and upstream deliberately; do not publish an application that has not been reviewed for its own authentication and security.

## Automated safety tests

The solution includes `Redro.Server.WorkloadIngress.Tests`, covering site-slug validation and upstream restrictions (loopback IP only, HTTP only, non-privileged ports, and no credentials, query, fragment, or base path). Run all tests with:

```powershell
dotnet test .\REDRO.Server.sln -c Release
```

## Current limits

This is an early ingress prototype, not a finished hosting platform:

- Site configuration is local JSON, not yet managed through the dashboard or a database.
- No public tunnel process is started or managed by this application.
- No TLS terminates in this process; it is intended to sit behind a trusted HTTPS tunnel provider.
- No per-site authentication, authorization, rate limits, upload policy, or customer access log UI exists yet.
- WebSockets and long-lived streaming routes have not been validated.
- The proxy does not rewrite application base paths. Configure the upstream app to work at its root path, or use a future path-aware deployment adapter.
- The ingress has no dynamic service discovery and no Docker/container orchestration yet.

Do not point a public tunnel at the Control Plane port. The only intended tunnel origin is `http://127.0.0.1:5088`, after each published upstream has been reviewed and secured. Until the missing security controls are implemented, use this prototype for local development and controlled testing only.

## Intended request flow

`Remote browser → HTTPS tunnel provider → local Workload Ingress (127.0.0.1:5088) → explicitly enabled loopback site`

The user's database and application data remain on the host. The tunnel provider is a transport relay, not the primary data store.
