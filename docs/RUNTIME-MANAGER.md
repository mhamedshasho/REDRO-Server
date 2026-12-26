# REDRO Runtime Provisioning Engine

## Scope of this milestone

This milestone adds the offline bundle verification foundation, a durable provisioning journal, a constrained stage-transition graph and a preflight planner. It does not yet install WSL, Ubuntu, Docker or application workloads.

## Offline package manifest

The bundle manifest is JSON with schema version 1 and the target platform `windows-x64-wsl2`. Each package entry declares a stable identifier, version, file name, exact byte size and SHA-256 digest.

The verifier:

- Rejects unsupported schema/product/platform identifiers.
- Rejects unknown JSON fields.
- Limits the package count to 256 and each package to 20 GiB.
- Requires unique package IDs and file names.
- Rejects path traversal, directory paths and reparse-point package files.
- Checks exact file size and streams SHA-256 verification.
- Uses fixed-time digest comparison.
- Never downloads packages or executes package contents.

The example manifest is a schema illustration only. Its placeholder digest and size are not a usable package.

**Integrity is not authenticity:** SHA-256 only verifies that a file matches the manifest. An attacker able to replace both can create a matching pair. Production bundles must verify a detached digital signature over the manifest using a pinned REDRO release public key before any package is trusted. Signature verification and key rotation are not implemented in this milestone.

## Durable provisioning journal

The journal records schema version, installation ID, last completed stage, update timestamp and a non-secret failure code. Writes use a same-directory temporary file, flush to disk and atomic replacement. Credentials, environment variables, package contents and customer data must never be written into the journal.

Allowed stages are sequential:

1. Preflight complete.
2. Bundle verified.
3. WSL prerequisites ready.
4. Distribution imported.
5. Docker installed.
6. Workloads loaded.
7. Health checks passed.
8. Completed.

Failure can return to preflight for a deliberate retry. Completed installations are terminal; upgrades must use a separate upgrade state machine and must never reset customer data.

## Preflight planner

Provisioning is blocked unless the host is Windows x64, the installer has the required elevation, hardware virtualization is available, WSL is available and the dedicated service identity has been provisioned. The planner is pure and does not modify Windows settings.

## Service identity decision

WSL distributions are registered per Windows user. Runtime provisioning must import and run the distribution under a dedicated, least-privilege Windows identity. Do not assume LocalSystem, LocalService or an interactive administrator's distribution registration is interchangeable.

The installer must use Windows-supported service-account provisioning and secure credential handling. It must not write account passwords to configuration, scripts, command-line arguments or logs. Until a secure identity provisioning design has been validated on all supported Windows editions, the engine must stop before WSL import.

## Next implementation steps

1. Verify detached manifest signatures using a pinned release key.
2. Add Windows host capability detection and edition/version compatibility policy.
3. Implement secure dedicated service identity provisioning.
4. Import the verified Ubuntu WSL package under that identity.
5. Configure and install Docker Engine/Compose from verified offline packages.
6. Load signed workload images and persist data outside disposable containers.
7. Add rollback boundaries and reboot integration tests.
