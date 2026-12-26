# REDRO Workload Ingress (prototype)

## Purpose

Workload Ingress is a separate HTTP process for explicitly published websites and APIs. It is intentionally separate from the REDRO Control Plane. It listens on loopback only and forwards requests only to configured loopback IP addresses and ports.

It does not expose the admin dashboard, database, Windows services, arbitrary LAN hosts, or arbitrary ports.

## Host prerequisites

- Windows 11 is the primary supported host; Windows 10 22H2 is compatibility-only and must remain security-patched.
- Install the .NET 10 ASP.NET Core Runtime to run the current framework-dependent build. Install the .NET 10 SDK instead if you will build or test from source; the SDK includes the runtime.
- No separate SQLite installation is needed for the current Control Plane. Workload Ingress itself has no database dependency.
- PowerShell 7 or Windows PowerShell 5.1 is used by administration scripts. Node.js and Docker are not required to run Workload Ingress.
- Self-contained Windows publishing and a signed end-user installer are planned but are not available yet.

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

For manual development, edit `src/Redro.Server.WorkloadIngress/appsettings.json` and configure a site entry. For dashboard-managed sites, configure the same absolute `REDRO_INGRESS_CONFIG_PATH` environment variable for both the Control Plane and Workload Ingress processes; the Control Plane writes this file atomically and Workload Ingress reloads it when it changes.

```json
{
  "Slug": "our-website-khalil",
  "UpstreamBaseUrl": "http://127.0.0.1:3000",
  "Enabled": true,
  "AccessMode": "PublicReadOnly",
  "AccessTokenEnvironmentVariable": ""
}
```

The upstream application must already be running on that local port. Site slugs must be 2–48 lowercase ASCII letters/digits with optional internal hyphens. Only IP-literal loopback addresses (`127.0.0.1` or `::1`) and non-privileged ports are accepted. Hostnames, external addresses, LAN addresses, HTTPS upstreams, embedded credentials, and upstream base paths are rejected.

### Access modes

Each enabled site must explicitly select an access mode:

- `PublicReadOnly`: public GET, HEAD, and OPTIONS only. POST, PUT, PATCH, and DELETE are rejected.
- `ProtectedApi`: supported API methods require an exact `Authorization: Bearer <token>` header. Configure `AccessTokenEnvironmentVariable` with the *name* of an operating-system environment variable, not the secret itself. The variable must contain at least 32 UTF-8 bytes. The ingress validates the bearer token and does not forward that ingress credential to the upstream application.

Example for a protected API:

```json
{
  "Slug": "private-api",
  "UpstreamBaseUrl": "http://127.0.0.1:3001",
  "Enabled": true,
  "AccessMode": "ProtectedApi",
  "AccessTokenEnvironmentVariable": "REDRO_PRIVATE_API_TOKEN"
}
```

Set `REDRO_PRIVATE_API_TOKEN` in the Windows service/process environment before starting the ingress. Never commit the token to appsettings, source control, or logs. Enabled protected sites fail startup if the environment variable is missing or shorter than 32 UTF-8 bytes.

The ingress applies a fixed-window limit of 120 requests per minute per configured site by default (set `Ingress:RateLimitPerSite` to change it; valid range 1–10000). Each configured slug receives its own bucket. Health checks and unknown/unconfigured routes share one bounded system bucket, preventing attacker-controlled paths from creating unbounded limiter partitions. Exceeding a bucket returns HTTP 429. Structured access logs record the configured site key (or system bucket), HTTP method, response status, and elapsed time; they deliberately omit raw paths, query strings, request bodies, authorization headers, and client addresses.

The dashboard's **Hosted sites** view is available to Owner and Admin accounts. It supports adding, enabling, disabling, and removing site records. Writes require the authenticated Control Plane session and CSRF token, are rate-limited, and create an audit event. The dashboard never stores bearer-token values; it stores only the environment-variable name. Configure the named secret in the environment of both services before enabling a Protected API site.

Set `REDRO_INGRESS_CONFIG_PATH` to the same absolute file path in both service environments. Example PowerShell for a development session:

```powershell
$env:REDRO_INGRESS_CONFIG_PATH = 'C:\ProgramData\REDRO\ingress-sites.json'
```

The file contains only site metadata and should be writable only by the REDRO service identity and local administrators. Do not place it in a web root or source-control checkout. If the variable is not configured, the Hosted sites API returns HTTP 503 and does not write to a guessed path. Existing appsettings sites remain the fallback when the shared file does not exist.

The public-facing local route becomes:

```
http://127.0.0.1:5088/s/our-website-khalil/
```

All routes are disabled by default in the sample configuration. Change the slug and upstream deliberately; do not publish an application that has not been reviewed for its own authentication and security.

## Automated safety tests

The solution includes `Redro.Server.WorkloadIngress.Tests`, covering site-slug validation, upstream restrictions, access modes, allowed HTTP methods, and bearer-token validation (loopback IP only, HTTP only, non-privileged ports, and no credentials, query, fragment, or base path). HTTP integration tests exercise the health route, unknown-site handling, read-only method rejection, protected-route authentication, and a real local upstream round-trip that verifies the ingress bearer token is not forwarded. Run all tests with:

```powershell
dotnet test .\REDRO.Server.sln -c Release
```

## Current limits

This is an early ingress prototype, not a finished hosting platform:

- Site configuration is local JSON managed through the authenticated dashboard; it is not stored in the Control Plane database.
- No public tunnel process is started or managed by this application.
- No TLS terminates in this process; it is intended to sit behind a trusted HTTPS tunnel provider.
- Authentication is available for protected APIs and read-only mode for public sites; there is no per-site identity system, configurable upload policy, or customer access log UI yet.
- Rate limits are per configured site (120 requests/minute by default), not per visitor.
- WebSockets and long-lived streaming routes have not been validated.
- The proxy does not rewrite application base paths. Configure the upstream app to work at its root path, or use a future path-aware deployment adapter.
- The ingress has no dynamic service discovery and no Docker/container orchestration yet.

Do not point a public tunnel at the Control Plane port. The only intended tunnel origin is `http://127.0.0.1:5088`, after each published upstream has been reviewed and secured. Until the missing security controls are implemented, use this prototype for local development and controlled testing only.

## Intended request flow

`Remote browser → HTTPS tunnel provider → local Workload Ingress (127.0.0.1:5088) → explicitly enabled loopback site`

The user's database and application data remain on the host. The tunnel provider is a transport relay, not the primary data store.
