As the Principal Fault Injection & Runtime Resilience Engineer Agent, I have analyzed the provided architecture blueprint, code, and organizational memory. My mission is to inject controlled chaos to validate the system's fault tolerance and prevent cascading failures.

---

## Deliverable 1: `ChaosExperimentSuite.cs`

This standalone fault injection harness utilizes Polly resilience strategies and custom test delegates to simulate various failure scenarios.

```csharp
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Polly;
using Polly.CircuitBreaker;
using Polly.Extensions.Http;
using Polly.Timeout;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.EntityFrameworkCore;
using System.Data.SqlClient; // For simulating SQL exceptions
using System.Text.Json; // For serializing OutboxMessage content

// --- Shared.Core (from provided code) ---
// Re-declaring necessary types from the provided API BACKEND IMPLEMENTATION for the chaos suite context.
// In a real scenario, these would be referenced from the actual project.

namespace Shared.Core
{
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
        public new static Result<TValue> Failure(string error, int statusCode = 400) => new(default, false, error, statusCode);
    }

    public class ServerReservation : TenantScopedEntity
    {
        public string IdempotencyKey { get; private set; } = string.Empty;
        public string ServerSpecCode { get; private set; } = string.Empty;
        public int CpuCores { get; private set; }
        public int RamGb { get; private set; }
        public ReservationStatus Status { get; private set; } = ReservationStatus.Reserved;
        public DateTime CreatedAtUtc { get; private set; }
        public DateTime? ConfirmedAtUtc { get; private set; }

        private ServerReservation() { }

        public ServerReservation(Guid tenantId, Guid customerId, string idempotencyKey, string serverSpecCode, int cpuCores, int ramGb)
            : base(tenantId, customerId)
        {
            if (string.IsNullOrWhiteSpace(idempotencyKey))
                throw new ArgumentException("Idempotency key is required.", nameof(idempotencyKey));
            if (string.IsNullOrWhiteSpace(serverSpecCode))
                throw new ArgumentException("Server spec code is required.", nameof(serverSpecCode));
            IdempotencyKey = idempotencyKey;
            ServerSpecCode = serverSpecCode;
            CpuCores = cpuCores;
            RamGb = ramGb;
            CreatedAtUtc = DateTime.UtcNow;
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

    public enum ReservationStatus
    {
        Reserved,
        Confirmed,
        Cancelled
    }

    public abstract class BaseEntity
    {
        public Guid Id { get; protected set; } = Guid.NewGuid();
        [System.ComponentModel.DataAnnotations.Timestamp]
        public byte[] RowVersion { get; protected set; } = Array.Empty<byte>();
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

    public class OutboxMessage
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Type { get; set; } = string.Empty;
        public string Content { get; set; } = string.Empty;
        public DateTime OccurredOnUtc { get; set; }
        public DateTime? ProcessedOnUtc { get; set; }
        public string? Error { get; set; }
    }
}

// --- Chaos Experiment Suite ---
namespace EnterpriseSystem.Chaos
{
    using Shared.Core; // Use the re-declared types

    public interface IExternalHttpClient
    {
        Task<HttpResponseMessage> GetAsync(string requestUri, CancellationToken cancellationToken = default);
        Task<HttpResponseMessage> PostAsync(string requestUri, HttpContent content, CancellationToken cancellationToken = default);
    }

    public interface ICacheService
    {
        Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default) where T : class;
        Task SetAsync<T>(string key, T value, TimeSpan? absoluteExpirationRelativeToNow = null, CancellationToken cancellationToken = default);
        Task RemoveAsync(string key, CancellationToken cancellationToken = default);
    }

    public interface IApplicationDbContext : IDisposable, IAsyncDisposable
    {
        DbSet<ServerReservation> ServerReservations { get; }
        DbSet<OutboxMessage> OutboxMessages { get; }
        Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
        Task<IDbContextTransaction> BeginTransactionAsync(CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// Simulates an external HTTP service, allowing injection of latency and errors.
    /// </summary>
    public class SimulatedExternalHttpClient : IExternalHttpClient
    {
        private readonly ILogger<SimulatedExternalHttpClient> _logger;
        private readonly Random _random = new();
        private Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? _faultInjectionHandler;

        public SimulatedExternalHttpClient(ILogger<SimulatedExternalHttpClient> logger)
        {
            _logger = logger;
        }

        public void ConfigureFaultInjection(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
        {
            _faultInjectionHandler = handler;
        }

        private async Task<HttpResponseMessage> ExecuteRequest(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (_faultInjectionHandler != null)
            {
                _logger.LogInformation("Fault injection active for {Method} {Uri}", request.Method, request.RequestUri);
                return await _faultInjectionHandler(request, cancellationToken);
            }

            // Default behavior: success with some simulated processing time
            var latency = _random.Next(50, 200); // Base latency
            await Task.Delay(latency, cancellationToken);
            _logger.LogInformation("Simulated external call to {Method} {Uri} completed in {Latency}ms", request.Method, request.RequestUri, latency);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"status\":\"success\"}") };
        }

        public Task<HttpResponseMessage> GetAsync(string requestUri, CancellationToken cancellationToken = default)
        {
            return ExecuteRequest(new HttpRequestMessage(HttpMethod.Get, requestUri), cancellationToken);
        }

        public Task<HttpResponseMessage> PostAsync(string requestUri, HttpContent content, CancellationToken cancellationToken = default)
        {
            return ExecuteRequest(new HttpRequestMessage(HttpMethod.Post, requestUri) { Content = content }, cancellationToken);
        }
    }

    /// <summary>
    /// Simulates a distributed cache service (e.g., Redis), allowing injection of failures.
    /// </summary>
    public class SimulatedCacheService : ICacheService
    {
        private readonly ILogger<SimulatedCacheService> _logger;
        private readonly Dictionary<string, object> _cache = new();
        private bool _isDown;
        private bool _simulateMisses;

        public SimulatedCacheService(ILogger<SimulatedCacheService> logger)
        {
            _logger = logger;
        }

        public void SetCacheStatus(bool isDown, bool simulateMisses = false)
        {
            _isDown = isDown;
            _simulateMisses = simulateMisses;
            _logger.LogWarning("Simulated cache status set: IsDown={IsDown}, SimulateMisses={SimulateMisses}", isDown, simulateMisses);
        }

        public async Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default) where T : class
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_isDown)
            {
                _logger.LogError("Simulated cache is down. Throwing exception for GetAsync('{Key}')", key);
                throw new Exception("Simulated Redis connection failure.");
            }
            if (_simulateMisses)
            {
                _logger.LogWarning("Simulating cache miss for GetAsync('{Key}')", key);
                return null;
            }

            await Task.Delay(50, cancellationToken); // Simulate network latency
            if (_cache.TryGetValue(key, out var value))
            {
                _logger.LogInformation("Cache hit for '{Key}'", key);
                return value as T;
            }
            _logger.LogInformation("Cache miss for '{Key}'", key);
            return null;
        }

        public async Task SetAsync<T>(string key, T value, TimeSpan? absoluteExpirationRelativeToNow = null, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_isDown)
            {
                _logger.LogError("Simulated cache is down. Throwing exception for SetAsync('{Key}')", key);
                throw new Exception("Simulated Redis connection failure.");
            }
            await Task.Delay(50, cancellationToken); // Simulate network latency
            _cache[key] = value!;
            _logger.LogInformation("Cache set for '{Key}'", key);
        }

        public async Task RemoveAsync(string key, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_isDown)
            {
                _logger.LogError("Simulated cache is down. Throwing exception for RemoveAsync('{Key}')", key);
                throw new Exception("Simulated Redis connection failure.");
            }
            await Task.Delay(50, cancellationToken); // Simulate network latency
            _cache.Remove(key);
            _logger.LogInformation("Cache removed for '{Key}'", key);
        }
    }

    /// <summary>
    /// Simulates an EF Core DbContext, allowing injection of SQL connection failures.
    /// </summary>
    public class SimulatedApplicationDbContext : IApplicationDbContext
    {
        private readonly ILogger<SimulatedApplicationDbContext> _logger;
        private bool _simulateConnectionExhaustion;
        private readonly List<ServerReservation> _reservations = new();
        private readonly List<OutboxMessage> _outboxMessages = new();

        public DbSet<ServerReservation> ServerReservations => new MockDbSet<ServerReservation>(_reservations);
        public DbSet<OutboxMessage> OutboxMessages => new MockDbSet<OutboxMessage>(_outboxMessages);

        public SimulatedApplicationDbContext(ILogger<SimulatedApplicationDbContext> logger)
        {
            _logger = logger;
        }

        public void SimulateConnectionExhaustion(bool exhaust)
        {
            _simulateConnectionExhaustion = exhaust;
            _logger.LogWarning("Simulated SQL connection exhaustion set to: {Exhaust}", exhaust);
        }

        public async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_simulateConnectionExhaustion)
            {
                _logger.LogError("Simulating SQL connection pool exhaustion. Throwing SqlException.");
                // Simulate a SQL connection timeout error (e.g., error code 10060)
                throw new SqlException("A network-related or instance-specific error occurred while establishing a connection to SQL Server. The server was not found or was not accessible. Verify that the instance name is correct and that SQL Server is configured to allow remote connections. (provider: TCP Provider, error: 0 - A connection attempt failed because the connected party did not properly respond after a period of time, or established connection failed because connected host has failed to respond.)", new Exception());
            }

            await Task.Delay(100, cancellationToken); // Simulate DB write latency
            _logger.LogInformation("Simulated SaveChangesAsync completed.");
            return 1; // Indicate one entity saved
        }

        public Task<IDbContextTransaction> BeginTransactionAsync(CancellationToken cancellationToken = default)
        {
            _logger.LogInformation("Simulated BeginTransactionAsync.");
            return Task.FromResult(new MockDbContextTransaction() as IDbContextTransaction);
        }

        public void Dispose() { _logger.LogInformation("Simulated DbContext disposed."); }
        public ValueTask DisposeAsync() { _logger.LogInformation("Simulated DbContext disposed asynchronously."); return ValueTask.CompletedTask; }

        // Simple MockDbSet for in-memory list operations
        private class MockDbSet<TEntity> : DbSet<TEntity> where TEntity : class
        {
            private readonly List<TEntity> _entities;
            public MockDbSet(List<TEntity> entities) => _entities = entities;
            public override IQueryable<TEntity> AsQueryable() => _entities.AsQueryable();
            public override TEntity Add(TEntity entity) { _entities.Add(entity); return entity; }
            public override void Remove(TEntity entity) { _entities.Remove(entity); }
            public override Task<TEntity?> FindAsync(params object?[]? keyValues)
            {
                if (typeof(TEntity) == typeof(ServerReservation) && keyValues != null && keyValues.Length > 0 && keyValues[0] is Guid id)
                {
                    return Task.FromResult(_entities.Cast<ServerReservation>().FirstOrDefault(r => r.Id == id) as TEntity);
                }
                return Task.FromResult<TEntity?>(null);
            }
        }

        private class MockDbContextTransaction : IDbContextTransaction
        {
            public Guid TransactionId => Guid.NewGuid();
            public void Commit() { }
            public Task CommitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
            public void Rollback() { }
            public Task RollbackAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    /// <summary>
    /// Represents a simplified MediatR-like command/query handler for testing.
    /// </summary>
    public interface IRequestHandler<TRequest, TResponse>
    {
        Task<TResponse> Handle(TRequest request, CancellationToken cancellationToken);
    }

    // Example Command/Query (simplified for chaos testing)
    public record ProcessStripeWebhookCommand(string EventId, string Payload);
    public record GetServerReservationByIdQuery(Guid ReservationId);
    public record UpdateReservationSpecsCommand(Guid ReservationId, string ServerSpecCode, int CpuCores, int RamGb, byte[] RowVersion);


    /// <summary>
    /// Simplified handler for processing Stripe webhooks, interacting with external services and DB.
    /// </summary>
    public class ProcessStripeWebhookCommandHandler : IRequestHandler<ProcessStripeWebhookCommand, Result>
    {
        private readonly IExternalHttpClient _externalHttpClient;
        private readonly IApplicationDbContext _dbContext;
        private readonly ILogger<ProcessStripeWebhookCommandHandler> _logger;

        public ProcessStripeWebhookCommandHandler(IExternalHttpClient externalHttpClient, IApplicationDbContext dbContext, ILogger<ProcessStripeWebhookCommandHandler> logger)
        {
            _externalHttpClient = externalHttpClient;
            _dbContext = dbContext;
            _logger = logger;
        }

        public async Task<Result> Handle(ProcessStripeWebhookCommand request, CancellationToken cancellationToken)
        {
            _logger.LogInformation("Processing Stripe webhook event: {EventId}", request.EventId);

            // Simulate an external call (e.g., to a payment gateway or notification service)
            try
            {
                var externalResponse = await _externalHttpClient.PostAsync("https://api.external-service.com/notify",
                    new StringContent(JsonSerializer.Serialize(new { request.EventId, Status = "Processed" }), System.Text.Encoding.UTF8, "application/json"),
                    cancellationToken);

                externalResponse.EnsureSuccessStatusCode(); // Throws for 4xx/5xx
                _logger.LogInformation("External service notified for event {EventId}", request.EventId);
            }
            catch (HttpRequestException ex)
            {
                _logger.LogError(ex, "Failed to notify external service for event {EventId}. Status: {StatusCode}", request.EventId, ex.StatusCode);
                return Result.Failure($"External notification failed: {ex.Message}", (int)(ex.StatusCode ?? HttpStatusCode.InternalServerError));
            }
            catch (OperationCanceledException)
            {
                _logger.LogWarning("External service notification for event {EventId} was cancelled.", request.EventId);
                return Result.Failure("External notification cancelled.", (int)HttpStatusCode.RequestTimeout);
            }

            // Simulate persisting a processed webhook and an outbox message (transactional outbox)
            try
            {
                using var transaction = await _dbContext.BeginTransactionAsync(cancellationToken);

                // Simulate idempotency check (simplified)
                var existingReservation = await _dbContext.ServerReservations
                    .FirstOrDefaultAsync(r => r.IdempotencyKey == request.EventId, cancellationToken);

                if (existingReservation != null)
                {
                    _logger.LogWarning("Webhook {EventId} already processed (idempotent).", request.EventId);
                    return Result.Success((int)HttpStatusCode.OK); // Idempotent success
                }

                var reservation = new ServerReservation(
                    tenantId: Guid.NewGuid(), // Simplified for test
                    customerId: Guid.NewGuid(), // Simplified for test
                    idempotencyKey: request.EventId,
                    serverSpecCode: "S1.medium",
                    cpuCores: 4,
                    ramGb: 8
                );
                _dbContext.ServerReservations.Add(reservation);

                _dbContext.OutboxMessages.Add(new OutboxMessage
                {
                    Type = "ServerQuotaProvisionedEvent",
                    Content = JsonSerializer.Serialize(new { reservation.Id, reservation.TenantId, reservation.CustomerId }),
                    OccurredOnUtc = DateTime.UtcNow
                });

                await _dbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                _logger.LogInformation("Webhook {EventId} processed and reservation created.", request.EventId);
                return Result.Success();
            }
            catch (DbUpdateException ex) when (ex.InnerException is SqlException sqlEx && sqlEx.Number == 2601) // Unique constraint violation for idempotency key
            {
                _logger.LogWarning(ex, "Idempotency key {EventId} already exists. Duplicate webhook.", request.EventId);
                return Result.Success((int)HttpStatusCode.OK); // Treat as success for idempotent operation
            }
            catch (DbUpdateConcurrencyException ex)
            {
                _logger.LogError(ex, "Concurrency conflict during webhook processing for {EventId}.", request.EventId);
                return Result.Failure("Concurrency conflict. Please retry.", (int)HttpStatusCode.Conflict);
            }
            catch (SqlException ex)
            {
                _logger.LogError(ex, "Database error during webhook processing for {EventId}. SQL Error Code: {ErrorCode}", request.EventId, ex.Number);
                return Result.Failure($"Database unavailable: {ex.Message}", (int)HttpStatusCode.ServiceUnavailable);
            }
            catch (OperationCanceledException)
            {
                _logger.LogWarning("Database operation for event {EventId} was cancelled.", request.EventId);
                return Result.Failure("Database operation cancelled.", (int)HttpStatusCode.RequestTimeout);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unhandled error processing webhook {EventId}", request.EventId);
                return Result.Failure($"Internal server error: {ex.Message}", (int)HttpStatusCode.InternalServerError);
            }
        }
    }

    /// <summary>
    /// Simplified handler for getting server reservations, interacting with cache and DB.
    /// </summary>
    public class GetServerReservationByIdQueryHandler : IRequestHandler<GetServerReservationByIdQuery, Result<ServerReservation>>
    {
        private readonly ICacheService _cacheService;
        private readonly IApplicationDbContext _dbContext;
        private readonly ILogger<GetServerReservationByIdQueryHandler> _logger;

        public GetServerReservationByIdQueryHandler(ICacheService cacheService, IApplicationDbContext dbContext, ILogger<GetServerReservationByIdQueryHandler> logger)
        {
            _cacheService = cacheService;
            _dbContext = dbContext;
            _logger = logger;
        }

        public async Task<Result<ServerReservation>> Handle(GetServerReservationByIdQuery request, CancellationToken cancellationToken)
        {
            _logger.LogInformation("Attempting to retrieve reservation {ReservationId}", request.ReservationId);
            string cacheKey = $"Reservation:{request.ReservationId}";

            try
            {
                var cachedReservation = await _cacheService.GetAsync<ServerReservation>(cacheKey, cancellationToken);
                if (cachedReservation != null)
                {
                    _logger.LogInformation("Reservation {ReservationId} found in cache.", request.ReservationId);
                    return Result<ServerReservation>.Success(cachedReservation);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to retrieve reservation {ReservationId} from cache. Falling back to database.", request.ReservationId);
                // Continue to database
            }

            // Fallback to database
            try
            {
                var reservation = await _dbContext.ServerReservations
                    .FirstOrDefaultAsync(r => r.Id == request.ReservationId, cancellationToken);

                if (reservation == null)
                {
                    _logger.LogWarning("Reservation {ReservationId} not found in database.", request.ReservationId);
                    return Result<ServerReservation>.Failure("Reservation not found.", (int)HttpStatusCode.NotFound);
                }

                // Attempt to cache