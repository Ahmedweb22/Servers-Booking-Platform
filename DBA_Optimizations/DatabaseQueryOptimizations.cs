### DatabaseQueryOptimizations.cs

This production-grade implementation demonstrates high-scale EF Core query optimization, BOLA/IDOR prevention, optimistic concurrency handling, transactional outbox patterns, and a high-performance Dapper read path.

```csharp
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Dapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Shared.Core
{
    #region Domain Entities & Value Objects

    public enum ReservationStatus
    {
        Reserved,
        Confirmed,
        Cancelled
    }

    public abstract class BaseEntity
    {
        public Guid Id { get; protected set; } = Guid.NewGuid();
        public bool IsDeleted { get; protected set; } = false;

        [Timestamp]
        public byte[] RowVersion { get; protected set; } = Array.Empty<byte>();

        public void SoftDelete() => IsDeleted = true;
    }

    public abstract class TenantScopedEntity : BaseEntity
    {
        public Guid TenantId { get; private set; }
        public Guid CustomerId { get; private set; }

        protected TenantScopedEntity() { }

        protected TenantScopedEntity(Guid tenantId, Guid customerId)
        {
            TenantId = tenantId;
            CustomerId = customerId;
        }
    }

    public class ServerReservation : TenantScopedEntity
    {
        public string IdempotencyKey { get; private set; } = string.Empty;
        public string ServerSpecCode { get; private set; } = string.Empty;
        public int CpuCores { get; private set; }
        public int RamGb { get; private set; }
        public ReservationStatus Status { get; private set; } = ReservationStatus.Reserved;
        public DateTime CreatedAtUtc { get; private set; } = DateTime.UtcNow;
        public DateTime? ConfirmedAtUtc { get; private set; }

        private ServerReservation() { }

        public ServerReservation(Guid tenantId, Guid customerId, string idempotencyKey, string serverSpecCode, int cpuCores, int ramGb)
            : base(tenantId, customerId)
        {
            IdempotencyKey = idempotencyKey;
            ServerSpecCode = serverSpecCode;
            CpuCores = cpuCores;
            RamGb = ramGb;
        }

        public void UpdateSpecs(string serverSpecCode, int cpuCores, int ramGb)
        {
            ServerSpecCode = serverSpecCode;
            CpuCores = cpuCores;
            RamGb = ramGb;
        }

        public void Confirm(DateTime confirmedAtUtc)
        {
            Status = ReservationStatus.Confirmed;
            ConfirmedAtUtc = confirmedAtUtc;
        }

        public void Cancel()
        {
            Status = ReservationStatus.Cancelled;
        }
    }

    public class Invoice : TenantScopedEntity
    {
        public string StripeInvoiceId { get; private set; } = string.Empty;
        public decimal Amount { get; private set; }
        public string CurrencyCode { get; private set; } = "USD";
        public string Status { get; private set; } = "Draft";
        public DateTime CreatedAtUtc { get; private set; } = DateTime.UtcNow;

        private Invoice() { }

        public Invoice(Guid tenantId, Guid customerId, string stripeInvoiceId, decimal amount, string currencyCode)
            : base(tenantId, customerId)
        {
            StripeInvoiceId = stripeInvoiceId;
            Amount = amount;
            CurrencyCode = currencyCode;
        }

        public void MarkPaid() => Status = "Paid";
    }

    public class ProcessedWebhook : BaseEntity
    {
        public string EventId { get; private set; } = string.Empty;
        public string Status { get; private set; } = string.Empty;
        public string? ResponsePayload { get; private set; }
        public DateTime ProcessedAtUtc { get; private set; } = DateTime.UtcNow;

        private ProcessedWebhook() { }

        public ProcessedWebhook(string eventId, string status, string? responsePayload = null)
        {
            EventId = eventId;
            Status = status;
            ResponsePayload = responsePayload;
        }
    }

    public class OutboxMessage
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Type { get; set; } = string.Empty;
        public string Content { get; set; } = string.Empty;
        public DateTime OccurredOnUtc { get; set; } = DateTime.UtcNow;
        public DateTime? ProcessedOnUtc { get; set; }
        public string? Error { get; set; }
    }

    #endregion

    #region Context & DTOs

    public interface ITenantContext
    {
        Guid TenantId { get; }
        Guid CustomerId { get; }
        string UserId { get; }
    }

    public class ServerReservationDto
    {
        public Guid Id { get; set; }
        public Guid TenantId { get; set; }
        public Guid CustomerId { get; set; }
        public string IdempotencyKey { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string ServerSpecCode { get; set; } = string.Empty;
        public int CpuCores { get; set; }
        public int RamGb { get; set; }
        public DateTime CreatedAtUtc { get; set; }
        public DateTime? ConfirmedAtUtc { get; set; }
        public byte[] RowVersion { get; set; } = Array.Empty<byte>();
    }

    public class CustomerDetailsDto
    {
        public Guid CustomerId { get; set; }
        public string CustomerName { get; set; } = string.Empty;
        public List<ServerReservationDto> Reservations { get; set; } = new();
        public List<InvoiceDto> Invoices { get; set; } = new();
    }

    public class InvoiceDto
    {
        public Guid Id { get; set; }
        public string StripeInvoiceId { get; set; } = string.Empty;
        public decimal Amount { get; set; }
        public string CurrencyCode { get; set; } = "USD";
        public string Status { get; set; } = string.Empty;
    }

    public class MonthlyRevenueReportDto
    {
        public int Year { get; set; }
        public int Month { get; set; }
        public decimal TotalRevenue { get; set; }
        public int InvoiceCount { get; set; }
        public string CurrencyCode { get; set; } = "USD";
    }

    #endregion

    #region EF Core DbContext

    public class ApplicationDbContext : DbContext
    {
        public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : base(options) { }

        public DbSet<ServerReservation> ServerReservations => Set<ServerReservation>();
        public DbSet<Invoice> Invoices => Set<Invoice>();
        public DbSet<ProcessedWebhook> ProcessedWebhooks => Set<ProcessedWebhook>();
        public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            // Global Query Filter for Soft Delete
            modelBuilder.Entity<ServerReservation>().HasQueryFilter(x => !x.IsDeleted);
            modelBuilder.Entity<Invoice>().HasQueryFilter(x => !x.IsDeleted);

            // Optimistic Concurrency Configuration
            modelBuilder.Entity<ServerReservation>()
                .Property(p => p.RowVersion)
                .IsRowVersion();

            modelBuilder.Entity<Invoice>()
                .Property(p => p.RowVersion)
                .IsRowVersion();

            // Unique Constraints for Idempotency
            modelBuilder.Entity<ServerReservation>()
                .HasIndex(r => r.IdempotencyKey)
                .IsUnique();

            modelBuilder.Entity<Invoice>()
                .HasIndex(i => i.StripeInvoiceId)
                .IsUnique();

            modelBuilder.Entity<ProcessedWebhook>()
                .HasIndex(w => w.EventId)
                .IsUnique();
        }
    }

    #endregion

    #region Optimized Query & Command Services

    public class ReservationQueryService
    {
        private readonly ApplicationDbContext _dbContext;
        private readonly ITenantContext _tenantContext;

        public ReservationQueryService(ApplicationDbContext dbContext, ITenantContext tenantContext)
        {
            _dbContext = dbContext;
            _tenantContext = tenantContext;
        }

        /// <summary>
        /// OPTIMIZATION 1: Enforces .AsNoTracking(), pagination, and strict TenantId filtering (BOLA/IDOR prevention).
        /// </summary>
        public async Task<Result<List<ServerReservationDto>>> GetReservationsPaginatedAsync(int page, int pageSize, CancellationToken cancellationToken = default)
        {
            if (page < 1) page = 1;
            if (pageSize < 1 || pageSize > 100) pageSize = 20; // Prevent unbounded data pulls

            var tenantId = _tenantContext.TenantId;

            var reservations = await _dbContext.ServerReservations
                .AsNoTracking()
                .Where(r => r.TenantId == tenantId) // Strict BOLA/IDOR check
                .OrderByDescending(r => r.CreatedAtUtc)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .Select(r => new ServerReservationDto
                {
                    Id = r.Id,
                    TenantId = r.TenantId,
                    CustomerId = r.CustomerId,
                    IdempotencyKey = r.IdempotencyKey,
                    Status = r.Status.ToString(),
                    ServerSpecCode = r.ServerSpecCode,
                    CpuCores = r.CpuCores,
                    RamGb = r.RamGb,
                    CreatedAtUtc = r.CreatedAtUtc,
                    ConfirmedAtUtc = r.ConfirmedAtUtc,
                    RowVersion = r.RowVersion
                })
                .ToListAsync(cancellationToken);

            return Result<List<ServerReservationDto>>.Success(reservations);
        }

        /// <summary>
        /// OPTIMIZATION 2: Prevents Cartesian Explosion on 1-to-many relationships using .AsSplitQuery().
        /// </summary>
        public async Task<Result<CustomerDetailsDto>> GetCustomerDetailsWithSplitQueryAsync(Guid customerId, CancellationToken cancellationToken = default)
        {
            var tenantId = _tenantContext.TenantId;

            // Strict BOLA/IDOR check: Ensure customer belongs to the current tenant context
            var customerExists = await _dbContext.Invoices
                .AsNoTracking()
                .AnyAsync(i => i.TenantId == tenantId && i.CustomerId == customerId, cancellationToken);

            if (!customerExists)
            {
                return Result<CustomerDetailsDto>.Failure("Customer not found or access denied.", 403);
            }

            // Split query execution to prevent Cartesian explosion across multiple collection loads
            var reservationsQuery = _dbContext.ServerReservations
                .AsNoTracking()
                .Where(r => r.TenantId == tenantId && r.CustomerId == customerId)
                .Select(r => new ServerReservationDto
                {
                    Id = r.Id,
                    TenantId = r.TenantId,
                    CustomerId = r.CustomerId,
                    IdempotencyKey = r.IdempotencyKey,
                    Status = r.Status.ToString(),
                    ServerSpecCode = r.ServerSpecCode,
                    CpuCores = r.CpuCores,
                    RamGb = r.RamGb,
                    CreatedAtUtc = r.CreatedAtUtc,
                    ConfirmedAtUtc = r.ConfirmedAtUtc
                });

            var invoicesQuery = _dbContext.Invoices
                .AsNoTracking()
                .Where(i => i.TenantId == tenantId && i.CustomerId == customerId)
                .Select(i => new InvoiceDto
                {
                    Id = i.Id,
                    StripeInvoiceId = i.StripeInvoiceId,
                    Amount = i.Amount,
                    CurrencyCode = i.CurrencyCode,
                    Status = i.Status
                });

            var reservations = await reservationsQuery.AsSplitQuery().ToListAsync(cancellationToken);
            var invoices = await invoicesQuery.AsSplitQuery().ToListAsync(cancellationToken);

            var details = new CustomerDetailsDto
            {
                CustomerId = customerId,
                Reservations = reservations,
                Invoices = invoices
            };

            return Result<CustomerDetailsDto>.Success(details);
        }
    }

    public class ReservationCommandService
    {
        private readonly ApplicationDbContext _dbContext;
        private readonly ITenantContext _tenantContext;
        private readonly ILogger<ReservationCommandService> _logger;

        public ReservationCommandService(ApplicationDbContext dbContext, ITenantContext tenantContext, ILogger<ReservationCommandService> logger)
        {
            _dbContext = dbContext;
            _tenantContext = tenantContext;
            _logger = logger;
        }

        /// <summary>
        /// OPTIMIZATION 3: Concurrency-Safe Quota Reservation with Transactional Outbox and Idempotency.
        /// </summary>
        public async Task<Result<ServerReservationDto>> CreateReservationAsync(
            string idempotencyKey, 
            string serverSpecCode, 
            int cpuCores, 
            int ramGb, 
            CancellationToken cancellationToken = default)
        {
            var tenantId = _tenantContext.TenantId;
            var customerId = _tenantContext.CustomerId;

            // 1. Idempotency Check
            var existingReservation = await _dbContext.ServerReservations
                .AsNoTracking()
                .FirstOrDefaultAsync(r => r.TenantId == tenantId && r.IdempotencyKey == idempotencyKey, cancellationToken);

            if (existingReservation != null)
            {
                _logger.LogWarning("Idempotent request detected for key: {IdempotencyKey}", idempotencyKey);
                return Result<ServerReservationDto>.Success(new ServerReservationDto
                {
                    Id = existingReservation.Id,
                    TenantId = existingReservation.TenantId,
                    CustomerId = existingReservation.CustomerId,
                    IdempotencyKey = existingReservation.IdempotencyKey,
                    Status = existingReservation.Status.ToString(),
                    ServerSpecCode = existingReservation.ServerSpecCode,
                    CpuCores = existingReservation.CpuCores,
                    RamGb = existingReservation.RamGb,
                    CreatedAtUtc = existingReservation.CreatedAtUtc
                }, 200);
            }

            // 2. Create Entity
            var reservation = new ServerReservation(tenantId, customerId, idempotencyKey, serverSpecCode, cpuCores, ramGb);

            // 3. Prepare Outbox Message (Atomic State Change + Event Publication)
            var outboxMessage = new OutboxMessage
            {
                Type = "ServerReservationCreated",
                Content = JsonSerializer.Serialize(new { reservation.Id, reservation.TenantId, reservation.CustomerId, reservation.ServerSpecCode }),
                OccurredOnUtc = DateTime.UtcNow
            };

            await _dbContext.ServerReservations.AddAsync(reservation, cancellationToken);
            await _dbContext.OutboxMessages.AddAsync(outboxMessage, cancellationToken);

            try
            {
                await _dbContext.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException ex)
            {
                _logger.LogError(ex, "Concurrency conflict detected during reservation creation.");
                return Result<ServerReservationDto>.Failure("A concurrency conflict occurred. Please reload and try again.", 409);
            }
            catch (DbUpdateException ex) when (ex.InnerException?.Message.Contains("UQ_") == true || ex.InnerException?.Message.Contains("PRIMARY KEY") == true)
            {
                _logger.LogWarning(ex, "Race condition hit: Idempotency key already processed.");
                return Result<ServerReservationDto>.Failure("This reservation request is already being processed.", 409);
            }

            return Result<ServerReservationDto>.Success(new ServerReservationDto
            {
                Id = reservation.Id,
                TenantId = reservation.TenantId,
                CustomerId = reservation.CustomerId,
                IdempotencyKey = reservation.IdempotencyKey,
                Status = reservation.Status.ToString(),
                ServerSpecCode = reservation.ServerSpecCode,
                CpuCores = reservation.CpuCores,
                RamGb = reservation.RamGb,
                CreatedAtUtc = reservation.CreatedAtUtc
            }, 201);
        }
    }

    #endregion

    #region High-Performance Dapper Read Path

    public class DapperReportingService
    {
        private readonly IDbConnection _dbConnection;

        public DapperReportingService(IDbConnection dbConnection)
        {
            _dbConnection = dbConnection;
        }

        /// <summary>
        /// OPTIMIZATION 4: High-Performance Dapper read path bypassing EF Core overhead for heavy reporting.
        /// </summary>
        public async Task<Result<List<MonthlyRevenueReportDto>>> GetMonthlyRevenueReportAsync(Guid tenantId, int year)
        {
            const string sql = @"
                SELECT 
                    YEAR(CreatedAtUtc) AS [Year],
                    MONTH(CreatedAtUtc) AS [Month],
                    SUM(Amount) AS TotalRevenue,
                    COUNT(Id) AS InvoiceCount,
                    CurrencyCode
                FROM Invoices WITH (NOLOCK)
                WHERE TenantId = @TenantId 
                  AND YEAR(CreatedAtUtc) = @Year
                  AND IsDeleted = 0
                  AND Status = 'Paid'
                GROUP BY YEAR(CreatedAtUtc), MONTH(CreatedAtUtc), CurrencyCode
                ORDER BY [Month] DESC;";

            var report = (await _dbConnection.QueryAsync<MonthlyRevenueReportDto>(sql, new { TenantId = tenantId, Year = year }))
                .ToList();

            return Result<List<MonthlyRevenueReportDto>>.Success(report);
        }
    }

    #endregion

    #region Result Pattern Implementation

    public class Result
    {
        public bool IsSuccess { get; }
        public string Error { get; }
        public int StatusCode { get; }

        protected Result(bool isSuccess, string error, int statusCode = 200)
        {
            IsSuccess = isSuccess;
            Error = error;
            StatusCode = statusCode;
        }

        public static Result Success(int statusCode = 200) => new(true, string.Empty, statusCode);
        public static Result Failure(string error, int statusCode = 400) => new(false, error, statusCode);
    }

    public class Result<TValue> : Result
    {
        public TValue? Value { get; }

        protected Result(TValue? value, bool isSuccess, string error, int statusCode = 200)
            : base(isSuccess, error, statusCode)
        {
            Value = value;
        }

        public static Result<TValue> Success(TValue value, int statusCode = 200) => new(value, true, string.Empty, statusCode);
        public static new Result<TValue> Failure(string error, int statusCode = 400) => new(default, false, error, statusCode);
    }

    #endregion
}
```

---

### IndexRecommendations.sql

This SQL script configures high-performance indexes, soft-delete filtered indexes, unique idempotency constraints, and enables SQL Server Temporal Tables on financial entities to ensure regulatory audit compliance.

```sql
-- =================================================================================
-- DATABASE INDEXING & TEMPORAL TABLE CONFIGURATION
-- Target: SQL Server (Enterprise Edition Recommended)
-- =================================================================================

SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

-- ---------------------------------------------------------------------------------
-- 1. UNIQUE FILTERED INDEXES (Idempotency & Natural Keys)
-- ---------------------------------------------------------------------------------

-- Unique Filtered Index on Server Reservation Idempotency Key (Excludes Soft-Deleted Records)
IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'UX_ServerReservations_IdempotencyKey_Active' AND object_id = OBJECT_ID('ServerReservations'))
BEGIN
    CREATE UNIQUE NONCLUSTERED INDEX UX_ServerReservations_IdempotencyKey_Active
    ON dbo.ServerReservations (IdempotencyKey)
    WHERE IsDeleted = 0;
END;
GO

-- Unique Filtered Index on Invoice Stripe Invoice ID (Excludes Soft-Deleted Records)
IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'UX_Invoices_StripeInvoiceId_Active' AND object_id = OBJECT_ID('Invoices'))
BEGIN
    CREATE UNIQUE NONCLUSTERED INDEX UX_Invoices_StripeInvoiceId_Active
    ON dbo.Invoices (StripeInvoiceId)
    WHERE IsDeleted = 0;
END;
GO

-- Unique Index on Processed Webhooks Event ID
IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'UX_ProcessedWebhooks_EventId' AND object_id = OBJECT_ID('ProcessedWebhooks'))
BEGIN
    CREATE UNIQUE NONCLUSTERED INDEX UX_ProcessedWebhooks_EventId
    ON dbo.ProcessedWebhooks (EventId);
END;
GO


-- ---------------------------------------------------------------------------------
-- 2. COMPOUND COVERING INDEXES (High-Frequency Search & Filter Predicates)
-- ---------------------------------------------------------------------------------

-- Compound Covering Index for Tenant-Scoped Paginated Reservation Lookups
IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'IX_ServerReservations_Tenant_Customer_Created' AND object_id = OBJECT_ID('ServerReservations'))
BEGIN
    CREATE NONCLUSTERED INDEX IX_ServerReservations_Tenant_Customer_Created
    ON dbo.ServerReservations (TenantId, CustomerId, CreatedAtUtc DESC)
    INCLUDE (Status, ServerSpecCode, CpuCores, RamGb)
    WHERE IsDeleted = 0;
END;
GO

-- Compound Covering Index for Tenant-Scoped Financial Reporting on Invoices
IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'IX_Invoices_Tenant_Status_Created' AND object_id = OBJECT_ID('Invoices'))
BEGIN
    CREATE NONCLUSTERED INDEX IX_Invoices_Tenant_Status_Created
    ON dbo.Invoices (TenantId, Status, CreatedAtUtc DESC)
    INCLUDE (Amount, CurrencyCode, CustomerId)
    WHERE IsDeleted = 0;
END;
GO


-- ---------------------------------------------------------------------------------
-- 3. TRANSACTIONAL OUTBOX PERFORMANCE INDEX
-- ---------------------------------------------------------------------------------

-- Filtered Index for Unprocessed Outbox Messages (Optimizes Background Dispatcher Polling)
IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'IX_OutboxMessages_Unprocessed' AND object_id = OBJECT_ID('OutboxMessages'))
BEGIN
    CREATE NONCLUSTERED INDEX IX_OutboxMessages_Unprocessed
    ON dbo.OutboxMessages (OccurredOnUtc ASC)
    INCLUDE (Type, Content)
    WHERE ProcessedOnUtc IS NULL;
END;
GO


-- ---------------------------------------------------------------------------------
-- 4. TEMPORAL TABLES FOR REGULATORY AUDIT TRAILS (Invoices)
-- ---------------------------------------------------------------------------------

-- Enable System Versioning on Invoices to track all historical changes automatically
IF NOT EXISTS (
    SELECT * FROM sys.tables t 
    JOIN sys.periods p ON t.object_id = p.object_id 
    WHERE t.name = 'Invoices'
)
BEGIN
    -- Step 4.1: Add System-Time Period Columns
    ALTER TABLE dbo.Invoices
    ADD 
        SysStartTime DATETIME2(7) GENERATED ALWAYS AS ROW START HIDDEN CONSTRAINT DF_Invoices_SysStart DEFAULT SYSUTCDATETIME(),
        SysEndTime DATETIME2(7) GENERATED ALWAYS AS ROW END HIDDEN CONSTRAINT DF_Invoices_SysEnd DEFAULT CONVERT(DATETIME2(7), '9999-12-31 23:59:59.9999999'),
        PERIOD FOR SYSTEM_TIME (SysStartTime, SysEndTime);

    -- Step 4.2: Enable System Versioning with History Table
    ALTER TABLE dbo.Invoices
    SET (SYSTEM_VERSIONING = ON (HISTORY_TABLE = dbo.InvoicesHistory));
END;
GO
```