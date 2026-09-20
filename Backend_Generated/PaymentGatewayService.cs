```csharp
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;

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
        public static new Result<TValue> Failure(string error, int statusCode = 400) => new(default, false, error, statusCode);
    }

    public class HttpResponseException : Exception
    {
        public HttpStatusCode StatusCode { get; }
        public string? ProblemDetailsType { get; }
        public string? ProblemDetailsTitle { get; }

        public HttpResponseException(HttpStatusCode statusCode, string message, string? problemDetailsType = null, string? problemDetailsTitle = null)
            : base(message)
        {
            StatusCode = statusCode;
            ProblemDetailsType = problemDetailsType;
            ProblemDetailsTitle = problemDetailsTitle;
        }
    }

    public abstract class BaseEntity
    {
        public Guid Id { get; protected set; } = Guid.NewGuid();

        [Timestamp]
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

    public enum ReservationStatus
    {
        Reserved,
        Confirmed,
        Cancelled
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
            if (cpuCores <= 0)
                throw new ArgumentException("CPU cores must be positive.", nameof(cpuCores));
            if (ramGb <= 0)
                throw new ArgumentException("RAM GB must be positive.", nameof(ramGb));

            IdempotencyKey = idempotencyKey;
            ServerSpecCode = serverSpecCode;
            CpuCores = cpuCores;
            RamGb = ramGb;
            Status = ReservationStatus.Reserved;
            CreatedAtUtc = DateTime.UtcNow;
        }

        public void UpdateSpecs(string serverSpecCode, int cpuCores, int ramGb)
        {
            if (string.IsNullOrWhiteSpace(serverSpecCode))
                throw new ArgumentException("Server spec code is required.", nameof(serverSpecCode));
            if (cpuCores <= 0)
                throw new ArgumentException("CPU cores must be positive.", nameof(cpuCores));
            if (ramGb <= 0)
                throw new ArgumentException("RAM GB must be positive.", nameof(ramGb));

            ServerSpecCode = serverSpecCode;
            CpuCores = cpuCores;
            RamGb = ramGb;
        }

        public void Confirm(DateTime confirmedAtUtc)
        {
            if (Status != ReservationStatus.Reserved)
                throw new InvalidOperationException("Only reserved reservations can be confirmed.");
            Status = ReservationStatus.Confirmed;
            ConfirmedAtUtc = confirmedAtUtc;
        }

        public void Cancel()
        {
            if (Status == ReservationStatus.Cancelled)
                throw new InvalidOperationException("Reservation is already cancelled.");
            Status = ReservationStatus.Cancelled;
        }
    }

    public class ProcessedWebhook : BaseEntity
    {
        public string EventId { get; private set; } = string.Empty;
        public string Status { get; private set; } = string.Empty;
        public string? ResponsePayload { get; private set; }
        public DateTime ProcessedAtUtc { get; private set; }

        private ProcessedWebhook() { }

        public ProcessedWebhook(string eventId, string status, DateTime processedAtUtc, string? responsePayload = null)
        {
            if (string.IsNullOrWhiteSpace(eventId))
                throw new ArgumentException("Event ID is required.", nameof(eventId));

            EventId = eventId;
            Status = status;
            ProcessedAtUtc = processedAtUtc;
            ResponsePayload = responsePayload;
        }

        public void MarkAsProcessed(string status, string? responsePayload = null)
        {
            Status = status;
            ResponsePayload = responsePayload;
            ProcessedAtUtc = DateTime.UtcNow;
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

        public static ServerReservationDto FromEntity(ServerReservation entity)
        {
            return new ServerReservationDto
            {
                Id = entity.Id,
                TenantId = entity.TenantId,
                CustomerId = entity.CustomerId,
                IdempotencyKey = entity.IdempotencyKey,
                Status = entity.Status.ToString(),
                ServerSpecCode = entity.ServerSpecCode,
                CpuCores = entity.CpuCores,
                RamGb = entity.RamGb,
                CreatedAtUtc = entity.CreatedAtUtc,
                ConfirmedAtUtc = entity.ConfirmedAtUtc,
                RowVersion = entity.RowVersion
            };
        }
    }

    public interface ITenantContext
    {
        Guid TenantId { get; }
        Guid CustomerId { get; }
        string UserId { get; }
    }

    public class HttpTenantContext : ITenantContext
    {
        private readonly IHttpContextAccessor _httpContextAccessor;

        public HttpTenantContext(IHttpContextAccessor httpContextAccessor)
        {
            _httpContextAccessor = httpContextAccessor;
        }

        public Guid TenantId
        {
            get
            {
                var context = _httpContextAccessor.HttpContext;
                if (context == null) throw new UnauthorizedAccessException("No HTTP context available.");

                var header = context.Request.Headers["X-Tenant-ID"].ToString();
                if (Guid.TryParse(header, out var tenantId)) return tenantId;

                var claim = context.User?.FindFirst("tenant_id")?.Value;
                if (Guid.TryParse(claim, out var claimTenantId)) return claimTenantId;

                throw new HttpResponseException(HttpStatusCode.Unauthorized, "Missing or invalid Tenant ID.");
            }
        }

        public Guid CustomerId
        {
            get
            {
                var context = _httpContextAccessor.HttpContext;
                if (context == null) throw new UnauthorizedAccessException("No HTTP context available.");

                var header = context.Request.Headers["X-Customer-ID"].ToString();
                if (Guid.TryParse(header, out var customerId)) return customerId;

                var claim = context.User?.FindFirst("customer_id")?.Value;
                if (Guid.TryParse(claim, out var claimCustomerId)) return claimCustomerId;

                throw new HttpResponseException(HttpStatusCode.Unauthorized, "Missing or invalid Customer ID.");
            }
        }

        public string UserId
        {
            get
            {
                var context = _httpContextAccessor.HttpContext;
                if (context == null) throw new UnauthorizedAccessException("No HTTP context available.");

                var claim = context.User?.FindFirst(ClaimTypes.NameIdentifier)?.Value 
                            ?? context.Request.Headers["X-User-ID"].ToString();

                if (string.IsNullOrEmpty(claim))
                    throw new HttpResponseException(HttpStatusCode.Unauthorized, "Missing or invalid User ID.");

                return claim;
            }
        }
    }

    public static class SsrfValidator
    {
        public static async Task<bool> IsSafeUrlAsync(string urlString)
        {
            if (!Uri.TryCreate(urlString, UriKind.Absolute, out var uri))
            {
                return false;
            }

            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            {
                return false;
            }

            var host = uri.DnsSafeHost;

            if (IPAddress.TryParse(host, out var ipAddress))
            {
                return IsSafeIp(ipAddress);
            }

            try
            {
                var ipAddresses = await Dns.GetHostAddressesAsync(host);
                foreach (var ip in ipAddresses)
                {
                    if (!IsSafeIp(ip))
                    {
                        return false;
                    }
                }
            }
            catch
            {
                return false;
            }

            return true;
        }

        private static bool IsSafeIp(IPAddress ip)
        {
            if (IPAddress.IsLoopback(ip)) return false;

            byte[] bytes = ip.GetAddressBytes();
            if (ip.AddressFamily == AddressFamily.InterNetwork)
            {
                if (bytes[0] == 10) return false;
                if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) return false;
                if (bytes[0] == 192 && bytes[1] == 168) return false;
                if (bytes[0] == 169 && bytes[1] == 254) return false;
            }
            else if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            {
                if ((bytes[0] & 0xFE) == 0xFC) return false;
                if (bytes[0] == 0xFE && (bytes[1] & 0xC0) == 0x80) return false;
                if (ip.Equals(IPAddress.IPv6Loopback)) return false;
            }

            return true;
        }
    }
}

namespace Application.DomainEvents
{
    public record ServerQuotaProvisionedEvent(Guid ReservationId, Guid TenantId, Guid CustomerId, string ServerSpecCode, int CpuCores, int RamGb);
}

namespace Application.Interfaces
{
    using Shared.Core;

    public interface IApplicationDbContext
    {
        DbSet<ServerReservation> ServerReservations { get; }
        DbSet<ProcessedWebhook> ProcessedWebhooks { get; }
        DbSet<OutboxMessage> OutboxMessages { get; }
        Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
        DatabaseFacade Database { get; }
    }
}

namespace Application.Features.Reservations
{
    using Application.DomainEvents;
    using Application.Interfaces;
    using Shared.Core;

    public record CreateReservationRequest(string ServerSpecCode, int CpuCores, int RamGb);

    public class CreateReservationRequestValidator : AbstractValidator<CreateReservationRequest>
    {
        public CreateReservationRequestValidator()
        {
            RuleFor(x => x.ServerSpecCode).NotEmpty().MaximumLength(50);
            RuleFor(x => x.CpuCores).GreaterThan(0).LessThanOrEqualTo(128);
            RuleFor(x => x.RamGb).GreaterThan(0).LessThanOrEqualTo(1024);
        }
    }

    public record CreateReservationCommand(CreateReservationRequest Request, string IdempotencyKey) : IRequest<Result<ServerReservationDto>>;

    public class CreateReservationCommandHandler : IRequestHandler<CreateReservationCommand, Result<ServerReservationDto>>
    {
        private readonly IApplicationDbContext _context;
        private readonly ITenantContext _tenantContext;
        private readonly ILogger<CreateReservationCommandHandler> _logger;

        public CreateReservationCommandHandler(
            IApplicationDbContext context,
            ITenantContext tenantContext,
            ILogger<CreateReservationCommandHandler> logger)
        {
            _context = context;
            _tenantContext = tenantContext;
            _logger = logger;
        }

        public async Task<Result<ServerReservationDto>> Handle(CreateReservationCommand command, CancellationToken cancellationToken)
        {
            var tenantId = _tenantContext.TenantId;
            var customerId = _tenantContext.CustomerId;

            // Enforce server-side Idempotency check
            var existingReservation = await _context.ServerReservations
                .AsNoTracking()
                .FirstOrDefaultAsync(r => r.TenantId == tenantId && r.IdempotencyKey == command.IdempotencyKey, cancellationToken);

            if (existingReservation != null)
            {
                _logger.LogInformation("Idempotent request detected. Returning existing reservation {ReservationId}", existingReservation.Id);
                return Result<ServerReservationDto>.Success(ServerReservationDto.FromEntity(existingReservation), 200);
            }

            var reservation = new ServerReservation(
                tenantId,
                customerId,
                command.Id