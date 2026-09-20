We need answer user. Need infer task? User gave role, standards, source policy, memory, feature goal, architecture blueprint, API backend implementation truncated. They likely expect deliverables: ProductionRunbook.md and PrometheusAlertRules.yaml. Need produce both? We are Principal SRE. Need ensure source-informed policy: define Prometheus alerting rules and SLO thresholds across Golden Signals, P1 runbooks for connection pool exhaustion, deadlock storms, service outages. Define RTO<15, RPO<5 DR backup/PITR standards. Deliverables two files. Need perhaps mention concrete evidence? They didn't ask to verify code. We can provide artifacts.

Need be careful: They specified deliverables exactly: ProductionRunbook.md and PrometheusAlertRules.yaml. We should output both in code blocks. Need include runbooks for database connection pool exhaustion, Redis cache breakdown, deadlocks, hung HTTP threads. Also circuit breaker thresholds, graceful degradation. Incident playbooks, DR procedures, post-mortem triage. Golden signals alert rules with annotations severity labels. SLOs, SLIs, error budgets, escalation. RTO/RPO. Maybe include OpenTelemetry metric alerts? They asked "Formulate Prometheus alert rules and OpenTelemetry metric alerts". PrometheusAlertRules.yaml can include Prometheus rules referencing OTel metrics if exported to Prometheus. We can mention OTel semantic conventions in rule expressions. Need maybe include Alertmanager route config? The file name PrometheusAlertRules.yaml. Could include PrometheusRule CRD? They want production-ready Prometheus/Alertmanager rule definitions. We can provide Prometheus rule groups and also Alertmanager config? But file name singular. Could include groups only. Maybe include severity labels, annotations runbook_url, dashboard_url, summary, description.

Need design. Context: feature: Stripe webhook invoicing, idempotency, concurrency-safe quota reservation. Need tailor alerts/runbooks to this app: Stripe webhooks, reservation API, SQL Server? EF Core. Redis cache. Multi-tenant. Outbox processor. Need mention connection pool exhaustion, deadlocks, Redis cache breakdown, hung HTTP threads. The app likely .NET. Metrics: ASP.NET Core, EF Core, Redis, Stripe webhook processing, outbox backlog, idempotency conflicts, DB pool.

Need produce robust runbook. Let's outline.

ProductionRunbook.md sections:
- Purpose/scope, service, SLOs, severity matrix.
- Golden Signals & SLOs:
  - SLIs: availability (successful HTTP 2xx/3xx non-5xx / total), latency p95/p99, webhook processing latency, reservation success, saturation.
  - SLOs:
    - Availability 99.99% monthly for /api/v1/reservations and Stripe webhook endpoint? Need careful: 99.99% = ~4.38 min downtime/month. Error budget 0.01% = 4.32 min. For 30d. For high volume.
    - Latency: p95 < 300ms, p99 < 1000ms for reads/writes? Maybe p95 < 500ms, p99 < 1500ms. Stripe webhook p95 < 2s? Stripe expects 2xx quickly. Use 200ms? Let's define sensible.
    - Webhook processing end-to-end p95 < 5s, p99 < 15s.
    - Errors: 5xx < 0.1%? User asked 5xx >1% alert. SLO 99.99 implies <0.01%? But alert threshold can be >1% critical. We can have warning >0.1% for SLO burn, critical >1%.
    - Saturation: CPU/mem >80% warning, >90% critical; DB pool >80% warning, >90% critical; Redis mem >80%; thread pool >80%.
- Error budget policy: burn rate alerts (fast 14.4x over 1h/5m, slow 6x over 6h/30m etc). Escalation: P1 if burn >14.4 for 5m? Or if 5xx >1% 5m, p99 >2s 5m, availability burn >14.4.
- Alert severities: P1 critical, P2 warning, P3 info. Paging.
- P1 Incident command: roles, comms, timeline, stabilization, recovery, postmortem.
- Runbooks:
  1. DB connection pool exhaustion
     - Symptoms: EF Core timeout, "Timeout expired. The timeout period elapsed prior to obtaining a connection from the pool", pool utilization >80%, HTTP 500s, p99 high.
     - Immediate: declare P1, check dashboards, recent deploys, traffic, long-running queries, connection leaks.
     - Diagnostics: SQL Server: sp_who2, sys.dm_exec_requests, sys.dm_exec_sessions, wait stats; EF Core logs; metrics: db.client.connections.usage, .idle, .pending; pool size config; open transactions; outbox processor stuck.
     - Mitigation: kill long queries? Set command timeout? Increase pool size temporarily? But careful: increasing can overload DB. Use circuit breaker/fallback: disable non-critical endpoints, queue webhooks, degrade read paths. Restart pods? Drain. Fix leak: ensure DbContext scoped, AsNoTracking, no manual connections. For immediate: scale app? Actually pool per app instance; if DB max_connections bottleneck, scaling increases connections. Better reduce concurrency via rate limiting, shed load, restart leaking instances one at a time. If deadlocks? Separate runbook.
     - Recovery: confirm pool usage <60%, 5xx <0.1%, p99 normal, backlog drains.
  2. Redis cache breakdown / cache stampede
     - Symptoms: cache hit ratio drops, Redis errors/timeouts, DB load spikes, latency, 5xx.
     - Diagnostics: Redis metrics (used_memory, evicted_keys, connected_clients, ops/sec, latency), network, Redis logs, key TTLs, hot keys.
     - Mitigation: enable local in-memory fallback, circuit breaker around Redis, rate limit, request coalescing, stale-while-revalidate, jitter TTLs, increase Redis, failover to replica, bypass cache for critical? Actually if cache down, bypass to DB but protect DB. Graceful degradation: serve stale from local cache, disable non-critical personalization, queue writes.
     - Recovery: Redis stable, cache warmed, DB load normal.
  3. Deadlocks / deadlock storms
     - Symptoms: SQL error 1205, transaction rollbacks, spikes in DbUpdateConcurrencyException? Deadlocks and concurrency conflicts. Outbox? Reservation updates.
     - Diagnostics: SQL Server Extended Events, deadlock graph, query plans, missing indexes, lock escalation, transaction isolation, EF Core queries, hot rows (tenant quota, reservation).
     - Mitigation: kill blocking sessions? Use KILL for blocker? Set DEADLOCK_PRIORITY LOW for batch? Retry with exponential backoff. Reduce concurrency. Disable outbox processor if it's causing? Use idempotency and unique constraints. For immediate: pause non-critical workers, throttle webhook processing, enable retry policy, reduce batch size.
     - Long-term: RCSI, optimize indexes, consistent access order, avoid long transactions, use RowVersion.
  4. Hung HTTP threads / thread pool starvation
     - Symptoms: high latency, requests queued, ThreadPool queue length, CPU low but latency high, async sync-over-async? .NET ThreadPool starvation.
     - Diagnostics: dotnet-counters (ThreadPool Queue Length, ThreadPool Thread Count), dotnet-dump, hangfire? Check sync-over-async, blocking .Result/.Wait(), long GC, lock contention, downstream timeouts.
     - Mitigation: restart pods one by one, increase min threads? Use async all the way, set timeouts, circuit breakers, shed load. For immediate: rolling restart, scale out, enable rate limiting, disable non-critical endpoints.
  5. Stripe webhook processing failure/backlog
     - Symptoms: outbox backlog, Stripe retries, signature verification failures, duplicate events, idempotency conflicts.
     - Diagnostics: ProcessedWebhook table, OutboxMessage backlog, Stripe dashboard, logs.
     - Mitigation: verify signature secret, process idempotently, replay from outbox, scale outbox processor, pause Stripe? Notify.
  6. Service outage / cascading failure
     - Circuit breaker thresholds: e.g., 5xx >50% over 10s, p99 >2s over 30s, pool >90%, Redis timeout >5% over 30s. Open for 30s, half-open 5 requests, close after 3 successes. Fallbacks: cached/stale reads, queue writes, 503 with Retry-After, degrade non-critical.
- DR:
  - RTO <15m, RPO <5m.
  - Backups: SQL Server full daily, differential hourly? transaction log every 5m to meet RPO. PITR to any point within retention. Redis: AOF everysec + RDB snapshots, but Redis not source of truth. Secrets in Key Vault. Stripe webhook idempotency store in DB.
  - PITR procedure: isolate app, restore latest full + diff + txn logs to point before incident, validate, promote, update connection strings, run integrity checks, replay outbox, reconcile Stripe.
  - Failover: multi-AZ, read replica, Redis Sentinel/Cluster, app multi-region? RTO<15m. Runbooks for region failover.
  - Backup verification: monthly restore test, quarterly DR game day, automated checks.
- Post-mortem triage checklist:
  - Timeline, impact, detection, root cause, 5 whys, remediation, action items, SLO error budget, customer comms, blameless.

PrometheusAlertRules.yaml:
Need define groups. Use Prometheus rule format:
groups:
- name: slo.golden-signals
  rules:
  - alert: ServiceAvailabilityErrorBudgetBurnFast
    expr: |
      (
        sum(rate(http_server_request_duration_seconds_count{job="enterprise-system", http_response_status_code=~"5.."}[5m]))
        /
        sum(rate(http_server_request_duration_seconds_count{job="enterprise-system"}[5m]))
      ) > (14.4 * 0.0001)
    for: 2m
    labels:
      severity: critical
      team: platform
      service: enterprise-system
      slo: availability
    annotations:
      summary: ...
      description: ...
      runbook_url: ...
Need use OTel metric names? OpenTelemetry semantic conventions: http.server.request.duration (OTel) but Prometheus exporter may convert to http_server_request_duration_seconds_bucket. Let's use likely names. For .NET Prometheus exporter, metrics: http_server_request_duration_seconds_bucket, http_server_request_duration_seconds_count, http_server_request_duration_seconds_sum. Or if using OTel Prometheus exporter, names: http_server_request_duration_seconds_bucket. Good.

Golden signals:
- Latency: p95/p99 via histogram_quantile.
  - alert: HighLatencyP95
    expr: histogram_quantile(0.95, sum(rate(http_server_request_duration_seconds_bucket{job="enterprise-system"}[5m])) by (le, route, method)) > 0.5
  - p99 > 1.5 or 2.
- Traffic: RPS maybe anomaly: too high? Alert on unusual drop? Golden signal traffic: RPS. Use alert on traffic drop >50% compared to 1h ago for critical endpoints? Or high RPS causing saturation. We'll include TrafficDropCritical and TrafficSurge.
- Errors: 5xx rate >1% for 5m critical. Also webhook processing errors.
- Saturation:
  - CPU >80% for 10m warning, >90% 5m critical.
  - Memory >80% warning, >90% critical.
  - DB connection pool >80% warning, >90% critical.
  - ThreadPool queue length >1000 for 5m.
  - Redis memory >80%, evictions >0.
- SLO burn rates:
  - Fast burn: 14.4 over 1h? Actually multi-window: 14.4x for 5m and 1h. We'll include 2 alerts: critical fast (14.4, 5m+1h), warning slow (6, 30m+6h). Need expr with both windows? Prometheus supports. Could use two separate alerts.
- DB deadlocks: increase in sql_server_deadlock_total? Metric maybe mssql_deadlocks_total. Alert if rate > 0.1/s for 5m.
- Connection pool exhaustion: db_client_connections_usage / db_client_connections_max > 0.8.
- Redis: redis_connected_clients, redis_evicted_keys_total rate > 0, redis_memory_used_bytes / maxmemory >0.8.
- Outbox backlog: outbox_messages_unprocessed > 1000 for 10m or oldest age >300s.
- Stripe webhook failures: webhook_processing_errors_total rate >0.
- Circuit breaker open: resilience4j? In .NET Polly, metrics? We can use custom metric circuit_breaker_state{state="open"} == 1. Alert.
- Idempotency conflicts: idempotency_conflicts_total > threshold? Not necessarily alert.
- Hung threads: process_thread_pool_queue_length > 1000.

Need include severity labels: critical, warning, info. Annotations: summary, description, runbook_url, dashboard_url, impact, action.

Need maybe include Alertmanager config? The file name PrometheusAlertRules.yaml. Could include `groups`. Alertmanager routes separate. But user asked "Prometheus/Alertmanager rule definitions". We can include only rules. Maybe add a comment for Alertmanager route example? But file name suggests Prometheus rules. We can include `# Alertmanager routing example` in runbook? Better keep file valid Prometheus rules. Prometheus rules don't include routes. If we include Alertmanager config, it's not PrometheusAlertRules.yaml. But we can mention Alertmanager routing in runbook.

Need maybe include `apiVersion: monitoring.coreos.com/v1 kind: PrometheusRule`? That's for Prometheus Operator. The user says PrometheusAlertRules.yaml. Production-ready could be raw Prometheus rules. I can provide raw `groups:` format to be directly usable with Prometheus. If they use operator, can wrap. Maybe include both? A file with `groups:` is valid for Prometheus rule_files. For Prometheus Operator, they need CRD. The filename "PrometheusAlertRules.yaml" maybe expects raw. I'll provide raw `groups:`.

Need ensure YAML syntax correct. Use `|` for expressions. Use proper indentation. Need not overdo but enough.

Let's draft ProductionRunbook.md. Need concise but complete. Desired oververbosity 5. But user asked complex deliverables. We can produce comprehensive. Maybe 2 files with sections. Let's structure.

Potential issue: The user provided code and feature goal but not explicitly asking to review. However role and deliverables indicate we should produce artifacts. We can start "Below are the two production artifacts..." Then code blocks.

Need maybe mention "Evidence disclaimer: This is a runbook/alert artifact; it does not assert a live check passed." The policy says do not claim a check passed without evidence. We won't.

Let's compose ProductionRunbook.md.

Detailed runbook content:

```
# ProductionRunbook.md

## 0. Service Context
- Service: EnterpriseSystem (Stripe webhook invoicing + quota reservation)
- Critical paths: POST /api/v1/stripe/webhook, POST /api/v1/reservations, GET /api/v1/reservations/{id}, OutboxProcessor
- Dependencies: SQL Server (primary), Redis, Stripe API, Key Vault, message broker? Outbox DB.
- Tenancy: strict TenantId filter; BOLA/IDOR must 403.

## 1. SLOs, SLIs, Error Budgets
| SLI | SLO | Window | Error Budget | Alert |
...
Availability: 99.99% successful non-5xx for critical endpoints. Error budget 0.01% = 4m19s/30d.
Latency: p95 < 300ms, p99 < 1000ms; webhook p95 < 2s, p99 < 10s.
Traffic: RPS baseline; alert drop >50% or surge >3x.
Errors: 5xx < 0.1% warning, >1% critical.
Saturation: CPU/Mem/Pool >80% warning, >90% critical.
Error budget burn: 14.4x fast (2m/1h) page; 6x slow (30m/6h) ticket.
```

Escalation:
- P1 page: primary on-call, secondary, incident commander. If not ack 5m escalate to engineering manager.
- P2 ticket.
- P3 backlog.

## 2. P1 Incident Command Checklist
- Declare, create channel, assign roles.
- Stabilize: freeze deploys, enable circuit breakers, shed load, failover.
- Diagnose using dashboards.
- Communicate every 15m.
- Recover: verify golden signals, error budget, backlog.
- Postmortem within 48h.

## 3. Runbooks
### 3.1 DB Connection Pool Exhaustion
Symptoms...
Immediate...
Diagnostics SQL...
Mitigation...
Recovery...
Escalation...
Prevention...

### 3.2 Redis Cache Breakdown
...

### 3.3 Deadlock Storms
...

### 3.4 Hung HTTP Threads / ThreadPool Starvation
...

### 3.5 Stripe Webhook Backlog & Idempotency Failures
...

### 3.6 Cascading Failure / Circuit Breaker & Degradation
- Thresholds: 
  - DB: pool >90% for 1m or query timeout >5% => open 30s.
  - Redis: timeout/error >5% over 30s => open 30s.
  - Stripe: 5xx/timeout >25% over 60s => open 60s.
  - HTTP downstream: 5xx >50% over 10s or p99 >2s over 30s => open 30s.
  - Half-open 5 requests, close after 3 successes.
- Degradation:
  - Redis: local memory cache, stale-while-revalidate, bypass non-critical.
  - DB: read-only mode, queue writes, 503 for non-critical.
  - Stripe: queue webhooks, return 200 after persist to outbox? Actually Stripe webhook should verify signature, persist event, return 200 quickly; process async. If processing fails, outbox retries.
  - Reservation: pessimistic? Use idempotency, 409 on concurrency, retry.

## 4. Disaster Recovery
- RTO <15m, RPO <5m.
- Backup standards:
  - SQL Server: Full daily, diff hourly, txn log every 5m to geo-redundant storage. Retention 35 days. PITR.
  - Redis: AOF everysec + RDB hourly; not source of truth.
  - Configuration/secrets: Key Vault backup.
- PITR procedure:
  1. Declare DR, stop writes/scale app to 0 or maintenance.
  2. Restore latest full + diff + txn logs to target time.
  3. Validate: DBCC CHECKDB, row counts, tenant isolation spot checks.
  4. Promote, update connection strings, restart app.
  5. Replay outbox, reconcile Stripe events from last processed event ID.
  6. Verify SLOs, then resume traffic.
- Region failover:
  - DNS traffic manager, promote read replica, Redis failover, secret sync. Target <15m.
- Testing:
  - Monthly restore test, quarterly game day, annual region failover.

## 5. Post-Mortem Triage Checklist
- Impact: duration, tenants, error budget consumed, revenue.
- Timeline: detection, escalation, mitigation, recovery.
- Root cause: 5 whys, contributing factors.
- Detection gaps: alert latency, missing metrics.
- Response gaps: runbook accuracy, access, comms.
- Action items: owner, due, priority.
- Blameless.

## 6. Dashboards & Queries
- PromQL for pool, latency, errors, deadlocks, Redis, outbox.
```

PrometheusAlertRules.yaml. Need write valid YAML. Let's design groups:
- group: enterprise-system.slo.golden-signals
  rules:
    - alert: EnterpriseSystemAvailabilityErrorBudgetBurnFast
      expr: |
        (
          sum(rate(http_server_request_duration_seconds_count{job="enterprise-system", http_response_status_code=~"5.."}[5m]))
          /
          sum(rate(http_server_request_duration_seconds_count{job="enterprise-system"}[5m]))
        ) > (14.4 * 0.0001)
        and
        (
          sum(rate(http_server_request_duration_seconds_count{job="enterprise-system", http_response_status_code=~"5.."}[1h]))
          /
          sum(rate(http_server_request_duration_seconds_count{job="enterprise-system"}[1h]))
        ) > (14.4 * 0.0001)
      for: 2m
      labels: severity: critical ...
      annotations...
    - alert: EnterpriseSystemAvailabilityErrorBudgetBurnSlow
      expr: similar > (6 * 0.0001) for 30m? Actually multi-window: 30m and 6h. for: 15m.
    - alert: HighErrorRate5xx
      expr: sum(rate(...{http_response_status_code=~"5.."}[5m])) / sum(rate(...[5m])) > 0.01
      for: 5m
    - alert: HighLatencyP95
      expr: histogram_quantile(0.95, sum(rate(http_server_request_duration_seconds_bucket{job="enterprise-system"}[5m])) by (le, route)) > 0.5
      for: 10m
    - alert: HighLatencyP99
      expr: histogram_quantile(0.99, ...) > 1.5
      for: 5m
    - alert: TrafficDropCritical
      expr: |
        sum(rate(http_server_request_duration_seconds_count{job="enterprise-system"}[5m]))
        < 0.5 * sum(rate(http_server_request_duration_seconds_count{job="enterprise-system"}[5m] offset 1h))
      for: 10m
    - alert: TrafficSurgeWarning
      expr: sum(rate(...[5m])) > 3 * sum(rate(...[5m] offset 1h))
      for: 10m
- group: enterprise-system.saturation
  rules:
    - alert: HighCpuSaturation
      expr: avg by (instance) (rate(process_cpu_seconds_total{job="enterprise-system"}[5m])) > 0.8
      for: 10m
    - alert: CriticalCpuSaturation
      expr: ... > 0.9 for 5m
    - alert: HighMemorySaturation
      expr: process_resident_memory_bytes / process_virtual_memory_max_bytes? Better container_memory_working_set_bytes / container_spec_memory_limit_bytes. But metrics vary. Use `container_memory_working_set_bytes{job="enterprise-system"} / container_spec_memory_limit_bytes{job="enterprise-system"} > 0.8`. Maybe too specific. Could use `process_resident_memory_bytes{job="enterprise-system"} > 0.8 * on(instance) kube_pod_container_resource_limits{resource="memory"}`. Complex. Keep simple: `container_memory_working_set_bytes{namespace="enterprise-system"} / container_spec_memory_limit_bytes{namespace="enterprise-system"} > 0.8`. 
    - alert: DbConnectionPoolExhaustion
      expr: max by (instance, pool) (db_client_connections_usage{job="enterprise-system"}) / max by (instance, pool) (db_client_connections_max{job="enterprise-system"}) > 0.8
      for: 5m
    - alert: DbConnectionPoolCritical
      expr: ... > 0.9 for 2m
    - alert: ThreadPoolQueueBacklog
      expr: process_thread_pool_queue_length{job="enterprise-system"} > 1000
      for: 5m
    - alert: RedisMemoryHigh
      expr: redis_memory_used_bytes{job="enterprise-system"} / redis_memory_max_bytes{job="enterprise-system"} > 0.8
      for: 10m
    - alert: RedisEvictions
      expr: rate(redis_evicted_keys_total{job="enterprise-system"}[5m]) > 0
      for: 5m
- group: enterprise-system.database.deadlocks
  rules:
    - alert: SqlServerDeadlockStorm
      expr: rate(sql_server_deadlocks_total{job="enterprise-system"}[5m]) > 0.1
      for: 5m
    - alert: DbConcurrencyConflicts
      expr: rate(db_update_concurrency_exceptions_total{job="enterprise-system"}[5m]) > 1
      for: 5m
- group: enterprise-system.webhooks.outbox
  rules:
    - alert: StripeWebhookProcessingErrors
      expr: rate(stripe_webhook_processing_errors_total{job="enterprise-system"}[5m]) > 0
      for: 5m
    - alert: OutboxBacklogHigh
      expr: outbox_messages_unprocessed{job="enterprise-system"} > 1000
      for: 10m
    - alert: OutboxOldestMessageAgeHigh
      expr: outbox_oldest_message_age_seconds{job="enterprise-system"} > 300
      for: 5m
    - alert: IdempotencyConflictSpike
      expr: rate(idempotency_conflicts_total{job="enterprise-system"}[5m]) > 5
      for: 10m
- group: enterprise-system.circuit-breakers
  rules:
    - alert: CircuitBreakerOpen
      expr: circuit_breaker_state{job="enterprise-system", state="open"} == 1
      for: 1m
    - alert: CircuitBreakerHalfOpenStuck
      expr: circuit_breaker_state{job="enterprise-system", state="half_open"} == 1
      for: 5m
- group: enterprise-system.redis.cache
  rules:
    - alert: RedisCacheHitRateLow
      expr: |
        sum(rate(redis_keyspace_hits_total{job="enterprise-system"}[5m]))
        /
        (sum(rate(redis_keyspace_hits_total{job="enterprise-system"}[5m])) + sum(rate(redis_keyspace_misses_total{job="enterprise-system"}[5m]))) < 0.5
      for: 10m
    - alert: RedisDown
      expr: up{job="enterprise-system-redis"} == 0
      for: 1m

Need maybe include annotations with runbook_url. For each alert, maybe not too verbose. But production-ready should have summary, description, severity, runbook_url. We can define common labels. Use YAML anchors? Prometheus rules don't support YAML anchors? YAML does, but Prometheus parses YAML, anchors maybe okay? But better avoid.

Need ensure no invalid YAML due to colon in summary. Quote strings. Use `summary: "..."`.

Need maybe include `keep_firing_for`? Not necessary.

Should we include Alertmanager routing? The file is PrometheusAlertRules.yaml. We can include a comment with Alertmanager route example at bottom? That would make file invalid for Prometheus rules if included. So keep only groups. Mention in runbook that Alertmanager routes critical to pager, warning to Slack.

Need maybe mention "OpenTelemetry metric alerts": Our Prometheus rules use OTel-compatible metric names. We can note in runbook that OTel collector exports metrics to Prometheus with names in rules. If using OTLP directly, Alertmanager not applicable. But we can include a section "OpenTelemetry mappings" in runbook: OTel signal names -> Prometheus metric. That satisfies.

Let's write final. Need be concise but enough. The final should contain two code blocks. Maybe start with brief note. Since desired oververbosity 5, but deliverables are large. We can produce.

Need check for any policy violations: no. Do not claim check passed. We can say "These are proposed artifacts; validate in staging before production." That's safe.

Let's craft final answer.

Potential issue: The user might expect the two deliverables only, not explanations. We can provide them.

Let's write ProductionRunbook.md in markdown. Use tables. Then PrometheusAlertRules.yaml.

Need include all required runbooks: database connection pool exhaustion, Redis cache breakdown, deadlocks, hung HTTP threads. Also service outages. Also RTO/RPO. Also circuit breaker thresholds. Also post-mortem.

Let's ensure runbook mentions idempotency and concurrency for Stripe webhook. Good.

Let's draft carefully.

ProductionRunbook.md:

```
# ProductionRunbook.md

> Scope: EnterpriseSystem API, Stripe webhook invoicing, ServerReservation quota, OutboxProcessor.
> Validation: Run in staging/game day. Do not claim live checks passed without evidence.

## 1. SLOs...
...
```

In SLO table, 99.99% availability. Error budget: monthly 30d = 4m19.2s. For 28d = 4m1.9s. Use 30d.

Escalation: P1 critical page, P2 warning Slack, P3 ticket.

Runbook sections. Use commands:

DB pool:
```
-- SQL Server
SELECT session_id, login_name, status, wait_type, blocking_session_id, cpu_time, total_elapsed_time, text
FROM sys.dm_exec_requests r
CROSS APPLY sys.dm_exec_sql_text(r.sql_handle)
WHERE r.session_id > 50;
```
Check EF Core:
- Ensure DbContext is scoped, not singleton.
- Check for `async` all the way; no `.Result`/`.Wait()`.
- Check connection string max pool size.
- Look for leaked `IDbContextTransaction`.

Mitigation:
- Scale down? Actually "reduce concurrency" by lowering `Max Pool Size`? No, if pool exhausted, increasing pool size may help if DB can handle. But if DB is bottleneck, reduce. Steps:
  1. Enable rate limiting on non-critical endpoints.
  2. Pause OutboxProcessor.
  3. Rolling restart of leaking pods.
  4. If DB has capacity, temporarily raise `Max Pool Size` and `Connection Timeout`? But must be careful.
  5. Kill long-running/blocking SQL sessions with approval.

Redis:
- Commands: `redis-cli INFO`, `redis-cli --latency`, `redis-cli MEMORY STATS`, `redis-cli CLIENT LIST`.
- Mitigation: failover to replica, enable local fallback, stale-while-revalidate, request coalescing, jitter TTL.

Deadlocks:
- SQL: `SELECT * FROM sys.dm_tran_locks`, Extended Events `system_health` deadlock graph.
- Mitigation: retry with backoff, reduce transaction scope, use RCSI, consistent ordering, add indexes.

Hung threads:
- `dotnet-counters monitor -p <pid> System.Runtime ThreadPool.QueueLength ThreadPool.ThreadCount`
- `dotnet-dump collect -p <pid>`, `dotnet-dump analyze`.
- Mitigation: rolling restart, scale out, fix sync-over-async, set HttpClient timeout, circuit breakers.

Service outage:
- Check circuit breaker metrics, dependency health, DB/Redis/Stripe.
- Degrade: return cached data, queue writes, 503 with Retry-After.

DR:
- RTO <15m, RPO <5m.
- Backups: SQL full daily 02:00 UTC, diff hourly, log every 5m. Retention 35d. PITR.
- PITR steps.
- Redis: AOF everysec, RDB hourly, replica in another AZ.
- Stripe: replay webhooks from Stripe dashboard for missed events; use ProcessedWebhook EventId unique constraint.

Post-mortem checklist.

Now PrometheusAlertRules.yaml. Let's ensure all expressions valid. Use `sum(rate(...))`. For histogram_quantile, need `by (le, route, method)`. For availability error budget burn, need sum of 5xx / total. But `http_response_status_code` label may be `http_response_status_code` in OTel? In Prometheus, OTel http.server.request.duration has attribute `http.response.status_code` which becomes `http_response_status_code`. Good.

For error budget, the SLO is 99.99%, so error ratio threshold = 0.0001. 14.4x burn = 0.00144. That's 0.144% error rate. 6x = 0.0006 (0.06%). Good.

Need maybe include `job="enterprise-system"` and `service="enterprise-system"`. Good.

For latency, p95 > 0.5s. p99 > 1.5s.

For traffic, use `offset 1h`. In PromQL, `sum(rate(http_server_request_duration_seconds_count{job="enterprise-system"}[5m] offset 1h))`. That's valid.

For CPU, `avg by (instance) (rate(process_cpu_seconds_total{job="enterprise-system"}[5m])) > 0.8`. `process_cpu_seconds_total` is counter. Good.

Memory: use `process_resident_memory_bytes{job="enterprise-system"} / process_virtual_memory_max_bytes{job="enterprise-system"} > 0.8` but virtual max may not exist. Better use container metrics. `container_memory_working_set_bytes{namespace="enterprise-system"} / container_spec_memory_limit_bytes{namespace="enterprise-system"} > 0.8`. This assumes cAdvisor. Good.

DB pool: `db_client_connections_usage` and `db_client_connections_max`. Might not be standard. Could use `mssql_connection_pool_active`? But .NET doesn't export pool metrics by default. Need custom metric. We can define custom metrics in app. The alert uses custom names. That's okay. In runbook mention custom metrics required.

ThreadPool: `process_thread_pool_queue_length` is not a standard .NET metric? `dotnet-counters` has `System.Runtime` `ThreadPool.QueueLength` -> Prometheus `system_runtime_threadpool_queue_length`. Actually .NET Prometheus exporter may export `system_runtime_threadpool_queue_length`. Let's use `system_runtime_threadpool_queue_length{job="enterprise-system"}`. Also `system_runtime_threadpool_thread_count`. Better.

Redis metrics: `redis_memory_used_bytes`, `redis_memory_max_bytes`, `redis_evicted_keys_total`, `redis_keyspace_hits_total`, `redis_keyspace_misses_total`. These are standard redis_exporter metrics.

SQL Server deadlocks: `sql_server_deadlocks_total`? Standard mssql_exporter has `mssql_deadlocks_total`? Actually `mssql_deadlocks_total`? Let's use `mssql_deadlocks_total{job="enterprise-system"}`. Or `sqlserver_deadlocks_total`. We can note metric names must match exporter. Use `mssql_deadlocks_total`. For concurrency exceptions, custom `db_update_concurrency_exceptions_total`.

Outbox: custom `outbox_messages_unprocessed`, `outbox_oldest_message_age_seconds`.

Stripe webhook: custom `stripe_webhook_processing_errors_total`.

Idempotency: custom `idempotency_conflicts_total`.

Circuit breaker: custom `circuit_breaker_state{state="open"}`. In Prometheus, if metric is a gauge with label state, expression `circuit_breaker_state{state="open"} == 1`. Good.

Need include annotations with runbook_url pointing to anchors. E.g., `runbook_url: "https://runbooks.example.com/enterprise-system#db-pool-exhaustion"`. Good.

Let's write YAML. Ensure indentation. Use `- alert: ...` etc.

Maybe group by:
- `enterprise-system.slo.golden-signals`
- `enterprise-system.saturation`
- `enterprise-system.database`
- `enterprise-system.redis`
- `enterprise-system.outbox-webhooks`
- `enterprise-system.circuit-breakers`

Let's include all.

Potential YAML pitfalls: In expressions with `>` and `>`, no issue. But in annotations, strings with `:` need quotes. We'll quote all.

Let's produce final. Need maybe mention "