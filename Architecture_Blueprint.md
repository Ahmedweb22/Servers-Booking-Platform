# Enterprise Clean Architecture Blueprint: Automated Stripe Webhook Invoicing & Concurrency-Safe Quota Reservation (.NET 10)

This document provides the complete, production-ready technical blueprint and implementation details for the **Integrated Enterprise System**. The architecture is designed to handle high-throughput Stripe webhooks, guarantee strict multi-tenant data isolation, prevent race conditions via optimistic concurrency control, and ensure eventual consistency using the Transactional Outbox pattern.

---

## 1. Architectural Blueprint & System Topology

### 1.1. Clean Architecture Layer Dependency & Data Flow

The system strictly adheres to Clean Architecture principles. Dependencies point inward toward the Domain layer.

```
+-----------------------------------------------------------------------------------+
|                                 PRESENTATION LAYER                                |
|      - StripeWebhookController             - ServerReservationController          |
|      - HttpTenantContext                   - GlobalExceptionHandlerMiddleware     |
+-----------------------------------------------------------------------------------+
                                         |
                                         | Uses (Sends Commands/Queries)
                                         v
+-----------------------------------------------------------------------------------+
|                                 APPLICATION LAYER                                 |
|      - CQRS Commands & Queries             - MediatR Behaviors (Validation, Log)  |
|      - ITenantContext Interface            - ICacheService Interface              |
+-----------------------------------------------------------------------------------+
                                         |
                                         | Implements / Persists
                                         v
+-----------------------------------------------------------------------------------+
|                               INFRASTRUCTURE LAYER                                |
|      - ApplicationDbContext (EF Core)      - RedisCacheService                    |
|      - StripeSignatureVerifier             - OutboxProcessor (BackgroundService)  |
+-----------------------------------------------------------------------------------+
                                         |
                                         | Depends on
                                         v
+-----------------------------------------------------------------------------------+
|                                   DOMAIN LAYER                                    |
|      - ServerReservation Aggregate         - ProcessedWebhook Entity              |
|      - Domain Events                       - Domain Exceptions                    |
+-----------------------------------------------------------------------------------+
```

### 1.2. Project Structure & Folder Layout

```
src/
├── EnterpriseSystem.Domain/
│   ├── Common/
│   │   ├── BaseEntity.cs
│   │   └── TenantScopedEntity.cs
│   ├── Entities/
│   │   └── ProcessedWebhook.cs
│   ├── Aggregates/
│   │   └── ServerReservation/
│   │       ├── ServerReservation.cs
│   │       ├── ReservationStatus.cs
│   │       └── Events/
│   │           └── ServerQuotaProvisionedEvent.cs
│   └── Exceptions/
│       └── DomainException.cs
├── EnterpriseSystem.Application/
│   ├── Common/
│   │   ├── Interfaces/
│   │   │   ├── IApplicationDbContext.cs
│   │   │   ├── ITenantContext.cs
│   │   │   └── ICacheService.cs
│   │   └── Behaviors/
│   │       ├── LoggingBehavior.cs
│   │       └── ValidationBehavior.cs
│   ├── Webhooks/
│   │   └── Commands/
│   │       ├── ProcessStripeWebhookCommand.cs
│   │       └── ProcessStripeWebhookCommandHandler.cs
│   └── Reservations/
│       ├── Commands/
│       │   ├── UpdateReservationSpecsCommand.cs
│       │   └── UpdateReservationSpecsCommandHandler.cs
│       ├── Queries/
│       │   ├── GetServerReservationByIdQuery.cs
│       │   └── GetServerReservationByIdQueryHandler.cs
│       └── Dtos/
│           ├── ServerReservationDto.cs
│           └── UpdateReservationSpecsRequest.cs
├── EnterpriseSystem.Infrastructure/
│   ├── Persistence/
│   │   ├── ApplicationDbContext.cs
│   │   ├── Configurations/
│   │   │   ├── ServerReservationConfiguration.cs
│   │   │   └── ProcessedWebhookConfiguration.cs
│   │   └── Outbox/
│   │       ├── OutboxMessage.cs
│   │       └── OutboxProcessor.cs
│   ├── Services/
│   │   ├── StripeSignatureVerifier.cs
│   │   └── RedisCacheService.cs
│   └── DependencyInjection.cs
└── EnterpriseSystem.Presentation/
    ├── Controllers/
    │   ├── ApiControllerBase.cs
    │   ├── v1/
    │   │   ├── StripeWebhookController.cs
    │   │   └── ServerReservationController.cs
    │   └── HealthController.cs
    ├── Middleware/
    │   ├── GlobalExceptionHandlerMiddleware.cs
    │   └── TenantContextMiddleware.cs
    └── Program.cs
```

### 1.3. Centralized Package Management (`Directory.Packages.props`)

```xml
<Project>
  <PropertyGroup>
    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
  </PropertyGroup>
  <ItemGroup>
    <!-- Microsoft & EF Core -->
    <PackageVersion Include="Microsoft.EntityFrameworkCore" Version="10.0.0-preview.1.25080.1" />
    <PackageVersion Include="Microsoft.EntityFrameworkCore.SqlServer" Version="10.0.0-preview.1.25080.1" />
    <PackageVersion Include="Microsoft.EntityFrameworkCore.Design" Version="10.0.0-preview.1.25080.1" />
    <PackageVersion Include="Microsoft.Extensions.DependencyInjection.Abstractions" Version="10.0.0-preview.1.25080.1" />
    <PackageVersion Include="Microsoft.Extensions.Hosting.Abstractions" Version="10.0.0-preview.1.25080.1" />
    <PackageVersion Include="Microsoft.Extensions.Caching.StackExchangeRedis" Version="10.0.0-preview.1.25080.1" />
    
    <!-- MediatR & FluentValidation -->
    <PackageVersion Include="MediatR" Version="12.4.1" />
    <PackageVersion Include="FluentValidation.DependencyInjectionExtensions" Version="11.11.0" />
    
    <!-- Stripe SDK -->
    <PackageVersion Include="Stripe.net" Version="45.1.0" />
    
    <!-- Observability & Logging -->
    <PackageVersion Include="Serilog.AspNetCore" Version="8.0.2" />
    <PackageVersion Include="Serilog.Sinks.Console" Version="6.0.0" />
    <PackageVersion Include="OpenTelemetry.Extensions.Hosting" Version="1.10.0" />
    <PackageVersion Include="OpenTelemetry.Instrumentation.AspNetCore" Version="1.10.0" />
    <PackageVersion Include="OpenTelemetry.Instrumentation.EntityFrameworkCore" Version="1.10.0-beta.1" />
    <PackageVersion Include="OpenTelemetry.Exporter.OpenTelemetryProtocol" Version="1.10.0" />
    
    <!-- Health Checks -->
    <PackageVersion Include="AspNetCore.HealthChecks.SqlServer" Version="9.0.0" />
    <PackageVersion Include="AspNetCore.HealthChecks.Redis" Version="9.0.0" />
  </ItemGroup>
</Project>
```

---

## 2. Domain Layer Implementation

### 2.1. Base Entities & Multi-Tenant Context

```csharp
// File: EnterpriseSystem.Domain/Common/BaseEntity.cs
using System.ComponentModel.DataAnnotations;

namespace EnterpriseSystem.Domain.Common;

public abstract class BaseEntity
{
    public Guid Id { get; protected set; } = Guid.NewGuid();

    [Timestamp]
    public byte[] RowVersion { get; protected set; } = Array.Empty<byte>();
}

// File: EnterpriseSystem.Domain/Common/TenantScopedEntity.cs
namespace EnterpriseSystem.Domain.Common;

public abstract class TenantScopedEntity : BaseEntity
{
    public Guid TenantId { get; private set; }
    public Guid CustomerId { get; private set; }

    protected TenantScopedEntity() { }

    protected TenantScopedEntity(Guid tenantId, Guid customerId)
    {
        if (tenantId == Guid.Empty) throw new ArgumentException("TenantId cannot be empty.", nameof(tenantId));
        if (customerId == Guid.Empty) throw new ArgumentException("CustomerId cannot be empty.", nameof(customerId));

        TenantId = tenantId;
        CustomerId = customerId;
    }
}
```

### 2.2. Server Reservation Aggregate Root

```csharp
// File: EnterpriseSystem.Domain/Aggregates/ServerReservation/ReservationStatus.cs
namespace EnterpriseSystem.Domain.Aggregates.ServerReservation;

public enum ReservationStatus
{
    Reserved,
    Confirmed,
    Cancelled,
    Expired
}

// File: EnterpriseSystem.Domain/Aggregates/ServerReservation/ServerReservation.cs
using EnterpriseSystem.Domain.Common;
using EnterpriseSystem.Domain.Exceptions;

namespace EnterpriseSystem.Domain.Aggregates.ServerReservation;

public class ServerReservation : TenantScopedEntity
{
    public string IdempotencyKey { get; private set; } = null!;
    public ReservationStatus Status { get; private set; }
    public string ServerSpecCode { get; private set; } = null!;
    public int CpuCores { get; private set; }
    public int RamGb { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? ConfirmedAtUtc { get; private set; }

    private ServerReservation() { } // Required for EF Core

    public ServerReservation(
        Guid tenantId, 
        Guid customerId, 
        string idempotencyKey, 
        string serverSpecCode, 
        int cpuCores, 
        int ramGb) 
        : base(tenantId, customerId)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
            throw new DomainException("Idempotency key is required.");
        if (string.IsNullOrWhiteSpace(serverSpecCode))
            throw new DomainException("Server specification code is required.");
        if (cpuCores <= 0)
            throw new DomainException("CPU cores must be greater than zero.");
        if (ramGb <= 0)
            throw new DomainException("RAM GB must be greater than zero.");

        IdempotencyKey = idempotencyKey;
        ServerSpecCode = serverSpecCode;
        CpuCores = cpuCores;
        RamGb = ramGb;
        Status = ReservationStatus.Reserved;
        CreatedAtUtc = DateTime.UtcNow;
    }

    public void Confirm()
    {
        if (Status != ReservationStatus.Reserved)
        {
            throw new DomainException($"Cannot confirm reservation. Invalid transition from {Status} to {ReservationStatus.Confirmed}.");
        }

        Status = ReservationStatus.Confirmed;
        ConfirmedAtUtc = DateTime.UtcNow;
    }

    public void Cancel()
    {
        if (Status != ReservationStatus.Reserved)
        {
            throw new DomainException($"Cannot cancel reservation. Invalid transition from {Status} to {ReservationStatus.Cancelled}.");
        }

        Status = ReservationStatus.Cancelled;
    }

    public void Expire()
    {
        if (Status != ReservationStatus.Reserved)
        {
            throw new DomainException($"Cannot expire reservation. Invalid transition from {Status} to {ReservationStatus.Expired}.");
        }

        Status = ReservationStatus.Expired;
    }

    public void UpdateSpecs(string serverSpecCode, int cpuCores, int ramGb)
    {
        if (Status != ReservationStatus.Reserved)
        {
            throw new DomainException("Specifications can only be modified while the reservation is in the 'Reserved' state.");
        }

        if (string.IsNullOrWhiteSpace(serverSpecCode))
            throw new DomainException("Server specification code cannot be empty.");
        if (cpuCores <= 0)
            throw new DomainException("CPU cores must be greater than zero.");
        if (ramGb <= 0)
            throw new DomainException("RAM GB must be greater than zero.");

        ServerSpecCode = serverSpecCode;
        CpuCores = cpuCores;
        RamGb = ramGb;
    }
}
```

### 2.3. Processed Webhook Entity (Idempotency Guard)

```csharp
// File: EnterpriseSystem.Domain/Entities/ProcessedWebhook.cs
using EnterpriseSystem.Domain.Common;

namespace EnterpriseSystem.Domain.Entities;

public class ProcessedWebhook : BaseEntity
{
    public string EventId { get; private set; } = null!;
    public string Status { get; private set; } = null!; // "Processing", "Processed", "Failed"
    public string? ResponsePayload { get; private set; }
    public DateTime ProcessedAtUtc { get; private set; }

    private ProcessedWebhook() { }

    public ProcessedWebhook(string eventId, string status, string? responsePayload = null)
    {
        if (string.IsNullOrWhiteSpace(eventId))
            throw new ArgumentException("Event ID cannot be empty.", nameof(eventId));

        EventId = eventId;
        Status = status;
        ResponsePayload = responsePayload;
        ProcessedAtUtc = DateTime.UtcNow;
    }

    public void MarkProcessed(string responsePayload)
    {
        Status = "Processed";
        ResponsePayload = responsePayload;
        ProcessedAtUtc = DateTime.UtcNow;
    }

    public void MarkFailed(string errorDetails)
    {
        Status = "Failed";
        ResponsePayload = errorDetails;
        ProcessedAtUtc = DateTime.UtcNow;
    }
}
```

### 2.4. Domain Exceptions

```csharp
// File: EnterpriseSystem.Domain/Exceptions/DomainException.cs
namespace EnterpriseSystem.Domain.Exceptions;

public class DomainException : Exception
{
    public DomainException(string message) : base(message) { }
}
```

---

## 3. Application Layer (CQRS & MediatR)

### 3.1. Interfaces

```csharp
// File: EnterpriseSystem.Application/Common/Interfaces/ITenantContext.cs
namespace EnterpriseSystem.Application.Common.Interfaces;

public interface ITenantContext
{
    Guid TenantId { get; }
    Guid CustomerId { get; }
    string UserId { get; }
}

// File: EnterpriseSystem.Application/Common/Interfaces/IApplicationDbContext.cs
using Microsoft.EntityFrameworkCore;
using EnterpriseSystem.Domain.Aggregates.ServerReservation;
using EnterpriseSystem.Domain.Entities;
using EnterpriseSystem.Infrastructure.Persistence.Outbox;

namespace EnterpriseSystem.Application.Common.Interfaces;

public interface IApplicationDbContext
{
    DbSet<ServerReservation> ServerReservations { get; }
    DbSet<ProcessedWebhook> ProcessedWebhooks { get; }
    DbSet<OutboxMessage> OutboxMessages { get; }
    
    Task<int> SaveChangesAsync(CancellationToken cancellationToken);
}

// File: EnterpriseSystem.Application/Common/Interfaces/ICacheService.cs
namespace EnterpriseSystem.Application.Common.Interfaces;

public interface ICacheService
{
    Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default);
    Task SetAsync<T>(string key, T value, TimeSpan expiration, CancellationToken cancellationToken = default);
    Task RemoveAsync(string key, CancellationToken cancellationToken = default);
}
```

### 3.2. Process Stripe Webhook Command & Handler

```csharp
// File: EnterpriseSystem.Application/Webhooks/Commands/ProcessStripeWebhookCommand.cs
using MediatR;

namespace EnterpriseSystem.Application.Webhooks.Commands;

public record ProcessStripeWebhookCommand(string RawJson, string SignatureHeader) : IRequest<string>;

// File: EnterpriseSystem.Application/Webhooks/Commands/ProcessStripeWebhookCommandHandler.cs
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Text.Json;
using EnterpriseSystem.Application.Common.Interfaces;
using EnterpriseSystem.Domain.Entities;
using EnterpriseSystem.Domain.Exceptions;
using EnterpriseSystem.Infrastructure.Persistence.Outbox;

namespace EnterpriseSystem.Application.Webhooks.Commands;

public class ProcessStripeWebhookCommandHandler : IRequestHandler<ProcessStripeWebhookCommand, string>
{
    private readonly IApplicationDbContext _context;
    private readonly ILogger<ProcessStripeWebhookCommandHandler> _logger;

    public ProcessStripeWebhookCommandHandler(
        IApplicationDbContext context,
        ILogger<ProcessStripeWebhookCommandHandler> logger)
    {
        _context = context;
        _logger = logger;
    }

    public async Task<string> Handle(ProcessStripeWebhookCommand request, CancellationToken cancellationToken)
    {
        // 1. Parse the Stripe Event (Signature verification occurs in the Controller/Infrastructure layer)
        using var document = JsonDocument.Parse(request.RawJson);
        var root = document.RootElement;
        var eventId = root.GetProperty("id").GetString() 
            ?? throw new DomainException("Missing Stripe Event ID.");
        var eventType = root.GetProperty("type").GetString();

        _logger.LogInformation("Processing Stripe Webhook Event {EventId} of type {EventType}", eventId, eventType);

        // 2. Idempotency Check: Query ProcessedWebhooks
        var existingWebhook = await _context.ProcessedWebhooks
            .FirstOrDefaultAsync(w => w.EventId == eventId, cancellationToken);

        if (existingWebhook != null)
        {
            if (existingWebhook.Status == "Processed")
            {
                _logger.LogInformation("Webhook Event {EventId} has already been processed. Returning cached response.", eventId);
                return existingWebhook.ResponsePayload ?? "Success (Cached)";
            }
            
            if (existingWebhook.Status == "Processing")
            {
                throw new InvalidOperationException($"Webhook Event {eventId} is currently being processed by another thread.");
            }
        }

        // 3. Insert "Processing" state to lock the event
        var webhookLock = new ProcessedWebhook(eventId, "Processing");
        if (existingWebhook == null)
        {
            _context.ProcessedWebhooks.Add(webhookLock);
            try
            {
                await _context.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                // Handle race condition where another thread inserted the same EventId concurrently
                throw new InvalidOperationException($"Concurrency conflict: Webhook Event {eventId} is already being processed.");
            }
        }

        // 4. Process Domain Logic inside a Transaction
        if (eventType == "invoice.payment_succeeded")
        {
            var dataObject = root.GetProperty("data").GetProperty("object");
            
            // Extract metadata for Tenant, Customer, and Reservation mapping
            var metadata = dataObject.GetProperty("metadata");
            if (!metadata.TryGetProperty("TenantId", out var tenantIdProp) || 
                !metadata.TryGetProperty("CustomerId", out var customerIdProp) ||
                !metadata.TryGetProperty("ReservationId", out var reservationIdProp))
            {
                var err = "Missing required multi-tenant metadata (TenantId, CustomerId, ReservationId) in Stripe payload.";
                webhookLock.MarkFailed(err);
                await _context.SaveChangesAsync(cancellationToken);
                throw new DomainException(err);
            }

            var tenantId = Guid.Parse(tenantIdProp.GetString()!);
            var customerId = Guid.Parse(customerIdProp.GetString()!);
            var reservationId = Guid.Parse(reservationIdProp.GetString()!);

            // Fetch the reservation. The Global Query Filter handles tenant scoping.
            var reservation = await _context.ServerReservations
                .FirstOrDefaultAsync(r => r.Id == reservationId, cancellationToken);

            if (reservation == null)
            {
                // BOLA/IDOR Check: Verify if the reservation exists ignoring filters to detect cross-tenant