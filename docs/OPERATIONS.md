# Operations and Recovery Model

## Customer experience

The customer dashboard should show a clear state, not raw infrastructure jargon:

- **Online:** node is reachable and health checks are passing.
- **Degraded:** node is reachable but one or more services need attention.
- **Connection lost:** the control plane has not received a recent heartbeat.
- **Powered off / unreachable:** the node cannot be contacted; the dashboard must not pretend it can issue commands to an offline PC.
- **Recovering:** the node has reconnected and is running its local recovery checks.

Customer actions should be limited to safe, understandable operations such as viewing status, downloading reports, requesting support and restarting approved application services.

## IT administrator workflow

1. Receive an incident with node identity, last-seen timestamp and affected component.
2. Review collected diagnostics and recent change/audit history.
3. Confirm whether the failure is power, internet, Windows, storage, database or application related.
4. Choose an approved repair action or open a secure support session.
5. Require confirmation for disruptive or destructive operations.
6. Verify service health after the action.
7. Record the outcome and customer-visible explanation.

## Internet interruption

- Local workloads must continue without the central dashboard when their local dependencies are healthy.
- Agent health collection continues on its 30-second local cadence while control-plane reconnect attempts are backed off.
- Control-plane retry delay starts at approximately 30 seconds, doubles on consecutive failures, is capped at five minutes, and applies 20% jitter to reduce synchronized reconnect storms.
- Telemetry is queued locally with a strict disk budget and retention policy.
- Reconnection uploads current state first, then eligible incident summaries.
- Never queue arbitrary remote shell commands for later execution.

## Power interruption

A powered-off PC cannot be reached by the dashboard. Recovery depends on:
- BIOS/UEFI setting such as Restore on AC Power Loss / AC Back.
- Windows configured to start the required services automatically.
- Storage and filesystem health after an unclean shutdown.
- Optional UPS for graceful shutdown and short outages.
- Optional Wake-on-LAN where the NIC, firmware, router and network path support it.

Do not claim guaranteed remote power-on. Wake-on-LAN is not reliable across every router, VLAN, Wi-Fi adapter, sleep state or internet provider topology.

## Long-running workloads

The product must support workloads that run for 12 hours or less without imposing an application runtime quota. Reliability tests must include extended operation, memory growth, log rotation, service restart, Windows update/reboot behavior and recovery from temporary network loss.

## Escalation

The customer should see:
- What failed.
- When it failed and when the node was last reachable.
- Which applications may be affected.
- Whether automatic recovery succeeded.
- What the customer can safely do.
- Whether IT intervention is required.

Advanced repair procedures belong to authorized IT administrators, not ordinary customer accounts.
