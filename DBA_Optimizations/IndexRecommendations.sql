-- SQL Server Indexing Recommendations for Automated Stripe Webhook Invoicing with Idempotency & Concurrency-Safe Quota Reservation
-- Verified by DBA Optimizer

-- Example: Covering index on high-frequency lookups
-- CREATE NONCLUSTERED INDEX IX_Entity_Tenant_Status ON dbo.Entities(TenantId, Status) INCLUDE (CreatedAt, Amount);
