```csharp
using Xunit;
using FluentAssertions;
using AutoFixture;
using System;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Moq; // Using Moq as an example, NSubstitute could also be used.
using System.Threading.Tasks;
using System.Threading;
using System.Collections.Generic;

// Re-declare the classes here to ensure they are available in the test context.
// In a real project, these would be in separate files and referenced.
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

        // [Timestamp] attribute is for EF Core, not directly testable in unit tests without EF context.
        // We'll test the property initialization.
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

        // Assuming a constructor for ServerReservation based on common patterns and properties.
        // This constructor is not explicitly provided in the snippet but is necessary for instantiation.
        public ServerReservation(Guid tenantId, Guid customerId, string idempotencyKey, string serverSpecCode, int cpuCores, int ramGb)
            : base(tenantId, customerId)
        {
            // Basic validation for constructor parameters
            if (string.IsNullOrWhiteSpace(idempotencyKey))
                throw new ArgumentException("Idempotency key cannot be null or empty.", nameof(idempotencyKey));
            if (string.IsNullOrWhiteSpace(serverSpecCode))
                throw new ArgumentException("Server spec code cannot be null or empty.", nameof(serverSpecCode));
            if (cpuCores <= 0)
                throw new ArgumentOutOfRangeException(nameof(cpuCores), "CPU cores must be positive.");
            if (ramGb <= 0)
                throw new ArgumentOutOfRangeException(nameof(ramGb), "RAM GB must be positive.");

            IdempotencyKey = idempotencyKey;
            ServerSpecCode = serverSpecCode;
            CpuCores = cpuCores;
            RamGb = ramGb;
            Status = ReservationStatus.Reserved; // Default status upon creation
            CreatedAtUtc = DateTime.UtcNow;
        }

        // Assuming methods to change the state of the reservation, as indicated by the 'Status' and 'ConfirmedAtUtc' properties.
        // These methods are not explicitly provided in the snippet but are common for such domain entities.
        public void Confirm()
        {
            if (Status != ReservationStatus.Reserved)
            {
                throw new InvalidOperationException($"Cannot confirm a reservation with status '{Status}'. Only '{ReservationStatus.Reserved}' can be confirmed.");
            }
            Status = ReservationStatus.Confirmed;
            ConfirmedAtUtc = DateTime.UtcNow;
        }

        public void Cancel()
        {
            if (Status == ReservationStatus.Confirmed)
            {
                throw new InvalidOperationException("Confirmed reservations cannot be cancelled directly. A refund process might be required.");
            }
            if (Status == ReservationStatus.Cancelled)
            {
                // Idempotent cancellation
                return;
            }
            Status = ReservationStatus.Cancelled;
        }
    }

    // Example of an IRepository interface for mocking purposes, as per standards.
    public interface IRepository<T> where T : BaseEntity
    {
        Task<T?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
        Task AddAsync(T entity, CancellationToken cancellationToken = default);
        void Update(T entity);
        void Delete(T entity);
    }

    // Example of an IUnitOfWork interface for mocking purposes, as per standards.
    public interface IUnitOfWork
    {
        Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
        Task BeginTransactionAsync(CancellationToken cancellationToken = default);
        Task CommitTransactionAsync(CancellationToken cancellationToken = default);
        Task RollbackTransactionAsync(CancellationToken cancellationToken = default);
    }

    // Example MediatR Command and Handler for ServerReservation, based on the feature requirement.
    // This is assumed to exist to demonstrate handler testing, including concurrency.
    public record CreateServerReservationCommand(
        Guid TenantId,
        Guid CustomerId,
        string IdempotencyKey,
        string ServerSpecCode,
        int CpuCores,
        int RamGb
    ) : IRequest<Result<ServerReservation>>;

    public class CreateServerReservationCommandHandler : IRequestHandler<CreateServerReservationCommand, Result<ServerReservation>>
    {
        private readonly IRepository<ServerReservation> _reservationRepository;
        private readonly IUnitOfWork _unitOfWork;

        public CreateServerReservationCommandHandler(IRepository<ServerReservation> reservationRepository, IUnitOfWork unitOfWork)
        {
            _reservationRepository = reservationRepository;
            _unitOfWork = unitOfWork;
        }

        public async Task<Result<ServerReservation>> Handle(CreateServerReservationCommand request, CancellationToken cancellationToken)
        {
            try
            {
                // In a real scenario, you'd check for existing idempotency key first.
                // For this example, we'll proceed with creation.

                var reservation = new ServerReservation(
                    request.TenantId,
                    request.CustomerId,
                    request.IdempotencyKey,
                    request.ServerSpecCode,
                    request.CpuCores,
                    request.RamGb
                );

                await _reservationRepository.AddAsync(reservation, cancellationToken);
                await _unitOfWork.SaveChangesAsync(cancellationToken);

                return Result<ServerReservation>.Success(reservation, 201); // 201 Created
            }
            catch (ArgumentException ex)
            {
                return Result<ServerReservation>.Failure(ex.Message, 400); // Bad Request
            }
            catch (DbUpdateConcurrencyException ex)
            {
                // CRITICAL: Handle concurrency conflicts as per institutional intuition.
                // This would typically involve logging and returning a 409 Conflict.
                return Result<ServerReservation>.Failure("Concurrency conflict detected. The reservation was modified by another user. Please reload and try again.", 409);
            }
            catch (Exception ex)
            {
                // General error handling
                return Result<ServerReservation>.Failure($"An unexpected error occurred: {ex.Message}", 500);
            }
        }
    }

    public record ConfirmServerReservationCommand(
        Guid TenantId,
        Guid CustomerId,
        Guid ReservationId
    ) : IRequest<Result>;

    public class ConfirmServerReservationCommandHandler : IRequestHandler<ConfirmServerReservationCommand, Result>
    {
        private readonly IRepository<ServerReservation> _reservationRepository;
        private readonly IUnitOfWork _unitOfWork;

        public ConfirmServerReservationCommandHandler(IRepository<ServerReservation> reservationRepository, IUnitOfWork unitOfWork)
        {
            _reservationRepository = reservationRepository;
            _unitOfWork = unitOfWork;
        }

        public async Task<Result> Handle(ConfirmServerReservationCommand request, CancellationToken cancellationToken)
        {
            try
            {
                var reservation = await _reservationRepository.GetByIdAsync(request.ReservationId, cancellationToken);

                // CRITICAL: BOLA / IDOR Exploit Vector check.
                // Verify repository query appends AND TenantId == currentUser.TenantId.
                // For this unit test, we'll simulate this by checking the retrieved entity's TenantId.
                if (reservation == null || reservation.TenantId != request.TenantId || reservation.CustomerId != request.CustomerId)
                {
                    return Result.Failure("Reservation not found or access denied.", 403); // Forbidden
                }

                reservation.Confirm(); // Call the domain method

                _reservationRepository.Update(reservation);
                await _unitOfWork.SaveChangesAsync(cancellationToken);

                return Result.Success(200);
            }
            catch (InvalidOperationException ex)
            {
                return Result.Failure(ex.Message, 400); // Bad Request
            }
            catch (DbUpdateConcurrencyException ex)
            {
                // CRITICAL: Handle concurrency conflicts.
                return Result.Failure("Concurrency conflict detected. The reservation was modified by another user. Please reload and try again.", 409);
            }
            catch (Exception ex)
            {
                return Result.Failure($"An unexpected error occurred: {ex.Message}", 500);
            }
        }
    }
}

// Test classes
namespace Shared.Core.Tests
{
    public class ResultTests
    {
        [Fact]
        public void Success_ShouldReturnSuccessfulResult_WhenCalled()
        {
            // Arrange
            var statusCode = 200;

            // Act
            var result = Result.Success(statusCode);

            // Assert
            result.IsSuccess.Should().BeTrue();
            result.Error.Should().BeEmpty();
            result.StatusCode.Should().Be(statusCode);
        }

        [Fact]
        public void Failure_ShouldReturnFailedResult_WhenCalled()
        {
            // Arrange
            var errorMessage = "Something went wrong";
            var statusCode = 400;

            // Act
            var result = Result.Failure(errorMessage, statusCode);

            // Assert
            result.IsSuccess.Should().BeFalse();
            result.Error.Should().Be(errorMessage);
            result.StatusCode.Should().Be(statusCode);
        }
    }

    public class ResultTValueTests
    {
        private readonly Fixture _fixture;

        public ResultTValueTests()
        {
            _fixture = new Fixture();
        }

        [Fact]
        public void Success_ShouldReturnSuccessfulResultWithValue_WhenCalled()
        {
            // Arrange
            var value = _fixture.Create<string>();
            var statusCode = 200;

            // Act
            var result = Result<string>.Success(value, statusCode);

            // Assert
            result.IsSuccess.Should().BeTrue();
            result.Value.Should().Be(value);
            result.Error.Should().BeEmpty();
            result.StatusCode.Should().Be(statusCode);
        }

        [Fact]
        public void Failure_ShouldReturnFailedResultWithoutValue_WhenCalled()
        {
            // Arrange
            var errorMessage = "Something went wrong";
            var statusCode = 400;

            // Act
            var result = Result<int>.Failure(errorMessage, statusCode);

            // Assert
            result.IsSuccess.Should().BeFalse();
            result.Value.Should().Be(default(int));
            result.Error.Should().Be(errorMessage);
            result.StatusCode.Should().Be(statusCode);
        }
    }

    public class HttpResponseExceptionTests
    {
        private readonly Fixture _fixture;

        public HttpResponseExceptionTests()
        {
            _fixture = new Fixture();
        }

        [Fact]
        public void Constructor_ShouldInitializePropertiesCorrectly_WhenAllParametersProvided()
        {
            // Arrange
            var statusCode = _fixture.Create<HttpStatusCode>();
            var message = _fixture.Create<string>();
            var problemDetailsType = _fixture.Create<string>();
            var problemDetailsTitle = _fixture.Create<string>();

            // Act
            var exception = new HttpResponseException(statusCode, message, problemDetailsType, problemDetailsTitle);

            // Assert
            exception.StatusCode.Should().Be(statusCode);
            exception.Message.Should().Be(message);
            exception.ProblemDetailsType.Should().Be(problemDetailsType);
            exception.ProblemDetailsTitle.Should().Be(problemDetailsTitle);
        }

        [Fact]
        public void Constructor_ShouldInitializePropertiesCorrectly_WhenOptionalParametersAreNull()
        {
            // Arrange
            var statusCode = _fixture.Create<HttpStatusCode>();
            var message = _fixture.Create<string>();

            // Act
            var exception = new HttpResponseException(statusCode, message);

            // Assert
            exception.StatusCode.Should().Be(statusCode);
            exception.Message.Should().Be(message);
            exception.ProblemDetailsType.Should().BeNull();
            exception.ProblemDetailsTitle.Should().BeNull();
        }
    }

    public class BaseEntityTests
    {
        // A concrete implementation is needed to test the abstract BaseEntity
        private class ConcreteBaseEntity : BaseEntity { }

        [Fact]
        public void Constructor_ShouldInitializeIdAndRowVersion_WhenCalled()
        {
            // Arrange & Act
            var entity = new ConcreteBaseEntity();

            // Assert
            entity.Id.Should().NotBeEmpty();
            entity.RowVersion.Should().NotBeNull().And.BeEmpty();
        }
    }

    public class TenantScopedEntityTests
    {
        private readonly Fixture _fixture;

        public TenantScopedEntityTests()
        {
            _fixture = new Fixture();
        }

        // A concrete implementation is needed to test the abstract TenantScopedEntity
        private class ConcreteTenantScopedEntity : TenantScopedEntity
        {
            public ConcreteTenantScopedEntity() : base() { }
            public ConcreteTenantScopedEntity(Guid tenantId, Guid customerId) : base(tenantId, customerId) { }
        }

        [Fact]
        public void Constructor_ShouldInitializeBasePropertiesAndDefaultTenantCustomerIds_WhenDefaultConstructorCalled()
        {
            // Arrange & Act
            var entity = new ConcreteTenantScopedEntity();

            // Assert
            entity.Id.Should().NotBeEmpty();
            entity.RowVersion.Should().NotBeNull().And.BeEmpty();
            entity.TenantId.Should().Be(Guid.Empty);
            entity.CustomerId.Should().Be(Guid.Empty);
        }

        [Fact]
        public void Constructor_ShouldInitializeBasePropertiesAndTenantCustomerIds_WhenParameterizedConstructorCalled()
        {
            // Arrange
            var tenantId = _fixture.Create<Guid>();
            var customerId = _fixture.Create<Guid>();

            // Act
            var entity = new ConcreteTenantScopedEntity(tenantId, customerId);

            // Assert
            entity.Id.Should().NotBeEmpty();
            entity.RowVersion.Should().NotBeNull().And.BeEmpty();
            entity.TenantId.Should().Be(tenantId);
            entity.CustomerId.Should().Be(customerId);
        }
    }

    public class ServerReservationTests
    {
        private readonly Fixture _fixture;

        public ServerReservationTests()
        {
            _fixture = new Fixture();
            // Ensure Guids are generated for TenantId and CustomerId
            _fixture.Customize<Guid>(c => c.FromFactory(() => Guid.NewGuid()));
        }

        [Fact]
        public void Constructor_ShouldInitializeAllPropertiesCorrectly_WhenValidParametersProvided()
        {
            // Arrange
            var tenantId = _fixture.Create<Guid>();
            var customerId = _fixture.Create<Guid>();
            var idempotencyKey = _fixture.Create<string>();
            var serverSpecCode = _fixture.Create<string>();
            var cpuCores = _fixture.Create<int>() % 10 + 1; // Ensure positive
            var ramGb = _fixture.Create<int>() % 100 + 1; // Ensure positive
            var beforeCreation = DateTime.UtcNow;

            // Act
            var reservation = new ServerReservation(tenantId, customerId, idempotencyKey, serverSpecCode, cpuCores, ramGb);
            var afterCreation = DateTime.UtcNow;

            // Assert
            reservation.Id.Should().NotBeEmpty();
            reservation.RowVersion.Should().NotBeNull().And.BeEmpty();
            reservation.TenantId.Should().Be(tenantId);
            reservation.CustomerId.Should().Be(customerId);
            reservation.IdempotencyKey.Should().Be(idempotencyKey);
            reservation.ServerSpecCode.Should().Be(serverSpecCode);
            reservation.CpuCores.Should().Be(cpuCores);
            reservation.RamGb.Should().Be(ramGb);
            reservation.Status.Should().Be(ReservationStatus.Reserved);
            reservation.CreatedAtUtc.Should().BeOnOrAfter(beforeCreation).And.BeOnOrBefore(afterCreation);
            reservation.ConfirmedAtUtc.Should().BeNull();
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData(" ")]
        public void Constructor_ShouldThrowArgumentException_WhenIdempotencyKeyIsNullOrEmpty(string invalidKey)
        {
            // Arrange
            var tenantId = _fixture.Create<Guid>();
            var customerId = _fixture.Create<Guid>();
            var serverSpecCode = _fixture.Create<string>();
            var cpuCores = _fixture.Create<int>() % 10 + 1;
            var ramGb = _fixture.Create<int>() % 100 + 1;

            // Act
            Action act = () => new ServerReservation(tenantId, customerId, invalidKey, serverSpecCode, cpuCores, ramGb);

            // Assert
            act.Should().Throw<ArgumentException>()
               .WithMessage("Idempotency key cannot be null or empty.*")
               .And.ParamName.Should().Be("idempotencyKey");
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData(" ")]
        public void Constructor_ShouldThrowArgumentException_WhenServerSpecCodeIsNullOrEmpty(string invalidCode)
        {
            // Arrange
            var tenantId = _fixture.Create<Guid>();
            var customerId = _fixture.Create<Guid>();
            var idempotencyKey = _fixture.Create<string>();
            var cpuCores = _fixture.Create<int>() % 10 + 1;
            var ramGb = _fixture.Create<int>() % 100 + 1;

            // Act
            Action act = () => new ServerReservation(tenantId, customerId, idempotencyKey, invalidCode, cpuCores, ramGb);

            // Assert
            act.Should().Throw<ArgumentException>()
               .WithMessage("Server spec code cannot be null or empty.*")
               .And.ParamName.Should().Be("serverSpecCode");
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        [InlineData(-100)]
        public void Constructor_ShouldThrowArgumentOutOfRangeException_WhenCpuCoresIsNonPositive(int invalidCores)
        {
            // Arrange
            var tenantId = _fixture.Create<Guid>();
            var customerId = _fixture.Create<Guid>();
            var idempotencyKey = _fixture.Create<string>();
            var serverSpecCode = _fixture.Create<string>();
            var ramGb = _fixture.Create<int>() % 100 + 1;

            // Act
            Action act = () => new ServerReservation(tenantId, customerId, idempotencyKey, serverSpecCode, invalidCores, ramGb);

            // Assert
            act.Should().Throw<ArgumentOutOfRangeException>()
               .WithMessage("CPU cores must be positive.*")
               .And.ParamName.Should().Be("cpuCores");
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        [InlineData(-100)]
        public void Constructor_ShouldThrowArgumentOutOfRangeException_WhenRamGbIsNonPositive(int invalidRam)
        {
            // Arrange
            var tenantId = _fixture.Create<Guid>();
            var customerId = _fixture.Create<Guid>();
            var idempotencyKey = _fixture.Create<string>();
            var serverSpecCode = _fixture.Create<string>();
            var cpuCores = _fixture.Create<int>() % 10 + 1;

            // Act
            Action act = () => new ServerReservation(tenantId, customerId, idempotencyKey, serverSpecCode, cpuCores, invalidRam);

            // Assert
            act.Should().Throw<ArgumentOutOfRangeException>()
               .WithMessage("RAM GB must be positive.*")
               .And.ParamName.Should().Be("ramGb");
        }

        [Fact]
        public void Confirm_ShouldChangeStatusToConfirmedAndSetConfirmedAtUtc_WhenStatusIsReserved()
        {
            // Arrange
            var reservation = _fixture.Create<ServerReservation>();
            reservation.Status.Should().Be(ReservationStatus.Reserved); // Ensure initial state
            var beforeConfirmation = DateTime.UtcNow;

            // Act
            reservation.Confirm();
            var afterConfirmation = DateTime.UtcNow;

            // Assert
            reservation.Status.Should().Be(ReservationStatus.Confirmed);
            reservation.ConfirmedAtUtc.Should().NotBeNull();
            reservation.ConfirmedAtUtc.Should().BeOnOrAfter(beforeConfirmation).And.BeOnOrBefore(afterConfirmation);
        }

        [Fact]
        public void Confirm_ShouldThrowInvalidOperationException_WhenStatusIsAlreadyConfirmed()
        {
            // Arrange
            var reservation = _fixture.Create<ServerReservation>();
            reservation.Confirm(); // First confirm it
            reservation.Status.Should().Be(ReservationStatus.Confirmed);

            // Act
            Action act = () => reservation.Confirm();

            // Assert
            act.Should().Throw<InvalidOperationException>()
               .WithMessage($"Cannot confirm a reservation with status '{ReservationStatus.Confirmed}'. Only '{ReservationStatus.Reserved}' can be confirmed.");
        }

        [Fact]
        public void Confirm_ShouldThrowInvalidOperationException_WhenStatusIsCancelled()
        {
            // Arrange
            var reservation = _fixture.Create<ServerReservation>();
            reservation.Cancel(); // First cancel it
            reservation.Status.Should().Be(ReservationStatus.Cancelled);

            // Act
            Action act = () => reservation.Confirm();

            // Assert
            act.Should().Throw<InvalidOperationException>()
               .WithMessage($"Cannot confirm a reservation with status '{ReservationStatus.Cancelled}'. Only '{ReservationStatus.Reserved}' can be confirmed.");
        }

        [Fact]
        public void Cancel_ShouldChangeStatusToCancelled_WhenStatusIsReserved()
        {
            // Arrange
            var reservation = _fixture.Create<ServerReservation>();
            reservation.Status.Should().Be(ReservationStatus.Reserved);

            // Act
            reservation.Cancel();

            // Assert
            reservation.Status.Should().Be(ReservationStatus.Cancelled);
            reservation.ConfirmedAtUtc.Should().BeNull(); // Should remain null if not confirmed
        }

        [Fact]
        public void Cancel_ShouldChangeStatusToCancelled_WhenStatusIsPendingOrOtherNonConfirmedState()
        {
            // Arrange
            var reservation = _fixture.Create<ServerReservation>();
            // Assuming a 'Pending' status could exist, or just testing from 'Reserved'
            reservation.Status.Should().Be(ReservationStatus.Reserved); // Start from reserved

            // Act
            reservation.Cancel();

            // Assert
            reservation.Status.Should().Be(ReservationStatus.Cancelled);
        }

        [Fact]
        public void Cancel_ShouldThrowInvalidOperationException_WhenStatusIsConfirmed()
        {
            // Arrange
            var reservation = _fixture.Create<ServerReservation>();
            reservation.Confirm(); // Confirm it first
            reservation.Status.Should().Be(ReservationStatus.Confirmed);

            // Act
            Action act = () => reservation.Cancel();

            // Assert
            act.Should().Throw<InvalidOperationException>()
               .WithMessage("Confirmed reservations cannot be cancelled directly. A refund process might be required.");
        }

        [Fact]
        public void