# REDRO Runtime Manager — Foundation

## Responsibility

The Runtime Manager is a Windows Service responsible for observing the managed WSL distribution and reporting its readiness. It is intentionally separate from the monitoring Agent and the Control Plane.

The initial implementation:

- Runs as the `REDRO Server Runtime Manager` Windows Service.
- Resolves `wsl.exe` from the Windows system directory rather than relying on an interactive user's PATH.
- Enumerates distributions registered to the service identity.
- Checks the configured distribution using a fixed, non-interactive `/usr/bin/true` probe.
- Uses argument-list process invocation; it does not concatenate user input into a shell command.
- Applies command timeouts and terminates timed-out WSL client processes.
- Logs readiness state without logging environment variables, credentials or customer data.
- Does not stop WSL or customer workloads when the Windows service stops.

## Important WSL identity constraint

WSL distributions are registered per Windows user. The Windows service identity must therefore be the same dedicated Windows identity that owns/imports the REDRO distribution. Registering the distribution under an administrator's interactive account and then running this service as LocalSystem or LocalService will not make that distribution visible to the service.

The production installer must provision a dedicated local service identity, import the distribution under that identity, apply least-privilege NTFS ACLs to the runtime data directory, and configure the Windows service to run under that identity. It must not store the account password in application configuration or logs. The installer must validate the service identity and distribution registration before declaring installation complete.

A Windows service configured for automatic startup can start the WSL distribution after boot without an interactive desktop login, provided the distribution is registered to that service identity and the host's WSL virtualization prerequisites are available. This behavior remains a release-gate integration test on every supported Windows edition.

## Deliberate non-goals for this foundation

- Importing or upgrading Ubuntu distributions.
- Installing Docker Engine or Compose.
- Loading application images.
- Starting PostgreSQL or Supabase-compatible services.
- Modifying Windows optional features.
- Creating or changing Windows service accounts.
- Exposing remote command execution.

These operations will be added only with signed, hash-verified offline packages, explicit state transitions, bounded retries, rollback, and audit records.

## Configuration

The service reads the `RuntimeManager` configuration section:

| Setting | Default | Bounds |
|---|---:|---:|
| `DistributionName` | `REDRO-Server` | Non-empty distribution name |
| `ProbeIntervalSeconds` | 30 | 10–300 seconds |
| `CommandTimeoutSeconds` | 20 | 5–120 seconds |

The current service uses safe defaults when optional configuration is absent. The installer must eventually write and validate the configured distribution name.

## Release gates

Before production use, validate on clean Windows 11 and supported Windows Server hosts:

1. Service starts at system boot before interactive sign-in.
2. The service identity can enumerate and start only its managed distribution.
3. The distribution becomes ready after a cold boot and after a Windows restart.
4. Restarting the Runtime Manager does not stop customer workloads.
5. Missing WSL, missing distribution, timeout and failed probes produce distinct actionable states.
6. Runtime data remains intact across service upgrades and Windows restarts.
