```csharp
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Shared.Core; // Assuming Shared.Core contains the base entities, Result, etc.

// --- Minimal API/Infrastructure Setup (for test context) ---
// These classes would typically reside in your main API project.
// They are included here for completeness and to make the tests executable.

namespace ApiProject
{
    public class Program
    {
        public static void Main(string[] args)
        {
            CreateHostBuilder(args).Build().Run();
        }

        public static IHostBuilder CreateHostBuilder(string[] args) =>
            Host.CreateDefaultBuilder(args)
                .ConfigureWebHostDefaults(webBuilder =>
                {
                    webBuilder.UseStartup<Startup>();
                });
    }

    public class Startup
    {
        public IConfiguration Configuration { get; }

        public Startup(IConfiguration configuration)
        {
            Configuration = configuration;
        }

        public void ConfigureServices(IServiceCollection services)
        {
            services.AddControllers(options =>
            {
                options.Filters.Add<HttpResponseExceptionFilter>(); // Global exception filter for Result objects
            });
            services.AddMediatR(cfg => cfg.RegisterServicesFromAssembly(typeof(Startup).Assembly));
            services.AddFluentValidation(fv => fv.RegisterValidatorsFromAssemblyContaining<CreateServerReservationCommandValidator>());

            // Configure DbContext with a default in-memory database for development/testing
            services.AddDbContext<AppDbContext>(options =>
                options.UseInMemoryDatabase("TestDatabase")); // Default for dev, overridden in tests

            // Authentication & Authorization
            services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                .AddJwtBearer(options =>
                {
                    options.TokenValidationParameters = new Microsoft.IdentityModel.Tokens.TokenValidationParameters
                    {
                        ValidateIssuer = false,
                        ValidateAudience = false,
                        ValidateLifetime = false,
                        ValidateIssuerSigningKey = false,
                        // For testing, we'll just use a simple scheme without actual token validation
                        // In real app, configure with a real signing key and issuer/audience
                        IssuerSigningKey = new Microsoft.IdentityModel.Tokens.SymmetricSecurityKey(Encoding.UTF8.GetBytes("super-secret-key-for-testing-only-1234567890"))
                    };
                });
            services.AddAuthorization(options =>
            {
                options.AddPolicy("TenantScoped", policy => policy.RequireClaim("TenantId"));
                options.AddPolicy("CustomerScoped", policy => policy.RequireClaim("CustomerId"));
            });

            // Rate Limiting
            services.AddRateLimiter(rateLimiterOptions =>
            {
                rateLimiterOptions.AddFixedWindowLimiter("fixed", options =>
                {
                    options.PermitLimit = 5;
                    options.Window = TimeSpan.FromSeconds(10);
                    options.QueueProcessingOrder = System.Threading.RateLimiting.QueueProcessingOrder.OldestFirst;
                    options.QueueLimit = 2;
                });
                rateLimiterOptions.RejectionStatusCode = (int)HttpStatusCode.TooManyRequests;
            });

            // Tenant Context Resolution
            services.AddScoped<ITenantContext, HttpTenantContext>();
            services.AddHttpContextAccessor(); // Required for HttpTenantContext
        }

        public void Configure(IApplicationBuilder app, IWebHostEnvironment env)
        {
            if (env.IsDevelopment())
            {
                app.UseDeveloperExceptionPage();
            }

            app.UseRouting();
            app.UseRateLimiter(); // Must be before UseAuthentication and UseAuthorization

            app.UseAuthentication();
            app.UseAuthorization();

            app.UseEndpoints(endpoints =>
            {
                endpoints.MapControllers();
            });
        }
    }

    public class AppDbContext : DbContext
    {
        private readonly ITenantContext _tenantContext;

        public AppDbContext(DbContextOptions<AppDbContext> options, ITenantContext tenantContext) : base(options)
        {
            _tenantContext = tenantContext;
        }

        public DbSet<ServerReservation> ServerReservations { get; set; } = default!;
        public DbSet<ProcessedWebhook> ProcessedWebhooks { get; set; } = default!;
        public DbSet<OutboxMessage> OutboxMessages { get; set; } = default!;

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            modelBuilder.Entity<ServerReservation>(entity =>
            {
                entity.HasIndex(e => e.IdempotencyKey).IsUnique();
                entity.Property(e => e.Status).HasConversion<string>(); // Store enum as string
            });

            modelBuilder.Entity<ProcessedWebhook>(entity =>
            {
                entity.HasIndex(e => e.EventId).IsUnique();
            });
        }

        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            foreach (var entry in ChangeTracker.Entries<TenantScopedEntity>())
            {
                if (entry.State == EntityState.Added)
                {
                    // Ensure TenantId and CustomerId are set from context for new entities
                    if (entry.Entity.TenantId == Guid.Empty)
                        entry.Property(nameof(TenantScopedEntity.TenantId)).CurrentValue = _tenantContext.TenantId;
                    if (entry.Entity.CustomerId == Guid.Empty)
                        entry.Property(nameof(TenantScopedEntity.CustomerId)).CurrentValue = _tenantContext.CustomerId;
                }
            }
            return base.SaveChangesAsync(cancellationToken);
        }
    }

    // MediatR Commands, Queries, Handlers
    public record CreateServerReservationRequest(string IdempotencyKey, string ServerSpecCode, int CpuCores, int RamGb);
    public record CreateServerReservationCommand(Guid TenantId, Guid CustomerId, string IdempotencyKey, string ServerSpecCode, int CpuCores, int RamGb) : IRequest<Result<ServerReservationDto>>;
    public record GetServerReservationQuery(Guid Id, Guid TenantId, Guid CustomerId) : IRequest<Result<ServerReservationDto>>;

    public class CreateServerReservationCommandValidator : AbstractValidator<CreateServerReservationCommand>
    {
        public CreateServerReservationCommandValidator()
        {
            RuleFor(x => x.IdempotencyKey).NotEmpty().WithMessage("Idempotency key is required.");
            RuleFor(x => x.ServerSpecCode).NotEmpty().WithMessage("Server spec code is required.");
            RuleFor(x => x.CpuCores).GreaterThan(0).WithMessage("CPU cores must be positive.");
            RuleFor(x => x.RamGb).GreaterThan(0).WithMessage("RAM GB must be positive.");
            RuleFor(x => x.TenantId).NotEmpty().WithMessage("TenantId is required.");
            RuleFor(x => x.CustomerId).NotEmpty().WithMessage("CustomerId is required.");
        }
    }

    public class CreateServerReservationCommandHandler : IRequestHandler<CreateServerReservationCommand, Result<ServerReservationDto>>
    {
        private readonly AppDbContext _dbContext;
        private readonly ILogger<CreateServerReservationCommandHandler> _logger;

        public CreateServerReservationCommandHandler(AppDbContext dbContext, ILogger<CreateServerReservationCommandHandler> logger)
        {
            _dbContext = dbContext;
            _logger = logger;
        }

        public async Task<Result<ServerReservationDto>> Handle(CreateServerReservationCommand request, CancellationToken cancellationToken)
        {
            // Idempotency check: First, check if a webhook event with this idempotency key has already been processed.
            // This is a simplified version; a real system might store the full response payload.
            var existingProcessedWebhook = await _dbContext.ProcessedWebhooks
                .FirstOrDefaultAsync(wh => wh.EventId == request.IdempotencyKey, cancellationToken);

            if (existingProcessedWebhook != null)
            {
                _logger.LogInformation("Idempotency key {Key} already processed. Returning existing result.", request.IdempotencyKey);
                // In a real scenario, you might retrieve the original reservation and return its DTO.
                // For this test, we'll assume the webhook processing implies a reservation was made.
                var existingReservation = await _dbContext.ServerReservations
                    .FirstOrDefaultAsync(sr => sr.IdempotencyKey == request.IdempotencyKey &&
                                               sr.TenantId == request.TenantId &&
                                               sr.CustomerId == request.CustomerId, cancellationToken);

                if (existingReservation != null)
                {
                    return Result<ServerReservationDto>.Success(ServerReservationDto.FromEntity(existingReservation), (int)HttpStatusCode.OK);
                }
                // If webhook processed but reservation not found (e.g., partial failure),
                // this is an edge case that needs more robust handling. For now, treat as new.
            }

            // Check for existing reservation with the same idempotency key (direct check)
            var existingServerReservation = await _dbContext.ServerReservations
                .FirstOrDefaultAsync(sr => sr.IdempotencyKey == request.IdempotencyKey &&
                                           sr.TenantId == request.TenantId &&
                                           sr.CustomerId == request.CustomerId, cancellationToken);

            if (existingServerReservation != null)
            {
                _logger.LogInformation("Server reservation with idempotency key {Key} already exists. Returning existing result.", request.IdempotencyKey);
                // Mark webhook as processed if it wasn't already
                if (existingProcessedWebhook == null)
                {
                    _dbContext.ProcessedWebhooks.Add(new ProcessedWebhook(request.IdempotencyKey, "Processed (Idempotent)", DateTime.UtcNow, JsonSerializer.Serialize(ServerReservationDto.FromEntity(existingServerReservation))));
                    await _dbContext.SaveChangesAsync(cancellationToken);
                }
                return Result<ServerReservationDto>.Success(ServerReservationDto.FromEntity(existingServerReservation), (int)HttpStatusCode.OK);
            }

            // Create new reservation
            var reservation = new ServerReservation(
                request.TenantId,
                request.CustomerId,
                request.IdempotencyKey,
                request.ServerSpecCode,
                request.CpuCores,
                request.RamGb
            );

            _dbContext.ServerReservations.Add(reservation);
            _dbContext.ProcessedWebhooks.Add(new ProcessedWebhook(request.IdempotencyKey, "Processed", DateTime.UtcNow, JsonSerializer.Serialize(ServerReservationDto.FromEntity(reservation))));

            await _dbContext.SaveChangesAsync(cancellationToken);

            return Result<ServerReservationDto>.Success(ServerReservationDto.FromEntity(reservation), (int)HttpStatusCode.Created);
        }
    }

    public class GetServerReservationQueryHandler : IRequestHandler<GetServerReservationQuery, Result<ServerReservationDto>>
    {
        private readonly AppDbContext _dbContext;
        private readonly ILogger<GetServerReservationQueryHandler> _logger;

        public GetServerReservationQueryHandler(AppDbContext dbContext, ILogger<GetServerReservationQueryHandler> logger)
        {
            _dbContext = dbContext;
            _logger = logger;
        }

        public async Task<Result<ServerReservationDto>> Handle(GetServerReservationQuery request, CancellationToken cancellationToken)
        {
            var reservation = await _dbContext.ServerReservations
                .AsNoTracking()
                .FirstOrDefaultAsync(sr => sr.Id == request.Id &&
                                           sr.TenantId == request.TenantId &&
                                           sr.CustomerId == request.CustomerId,
                                     cancellationToken);

            if (reservation == null)
            {
                _logger.LogWarning("Server reservation {Id} not found for Tenant {TenantId} and Customer {CustomerId}.", request.Id, request.TenantId, request.CustomerId);
                return Result<ServerReservationDto>.Failure("Server reservation not found.", (int)HttpStatusCode.NotFound);
            }

            return Result<ServerReservationDto>.Success(ServerReservationDto.FromEntity(reservation));
        }
    }

    [ApiController]
    [Route("api/server-reservations")]
    [Authorize] // All endpoints require authentication
    public class ServerReservationsController : ControllerBase
    {
        private readonly IMediator _mediator;
        private readonly ITenantContext _tenantContext;

        public ServerReservationsController(IMediator mediator, ITenantContext tenantContext)
        {
            _mediator = mediator;
            _tenantContext = tenantContext;
        }

        [HttpPost]
        [Authorize(Policy = "TenantScoped")] // Requires TenantId claim
        [EnableRateLimiting("fixed")]
        public async Task<IActionResult> CreateReservation([FromBody] CreateServerReservationRequest request, [FromHeader(Name = "X-Idempotency-Key")] string? idempotencyKey)
        {
            if (string.IsNullOrWhiteSpace(idempotencyKey))
            {
                return BadRequest(Result.Failure("X-Idempotency-Key header is required.", (int)HttpStatusCode.BadRequest));
            }

            var command = new CreateServerReservationCommand(
                _tenantContext.TenantId,
                _tenantContext.CustomerId,
                idempotencyKey, // Use header for idempotency
                request.ServerSpecCode,
                request.CpuCores,
                request.RamGb
            );

            var result = await _mediator.Send(command);

            if (result.IsSuccess)
            {
                return StatusCode(result.StatusCode, result.Value);
            }
            return StatusCode(result.StatusCode, result.Error);
        }

        [HttpGet("{id:guid}")]
        [Authorize(Policy = "CustomerScoped")] // Requires CustomerId claim
        public async Task<IActionResult> GetReservation(Guid id)
        {
            var query = new GetServerReservationQuery(id, _tenantContext.TenantId, _tenantContext.CustomerId);
            var result = await _mediator.Send(query);

            if (result.IsSuccess)
            {
                return Ok(result.Value);
            }
            return StatusCode(result.StatusCode, result.Error);
        }
    }

    // Global Exception Filter to handle Result objects and map to HTTP responses
    public class HttpResponseExceptionFilter : IActionFilter, IOrderedFilter
    {
        public int Order => int.MaxValue - 10;

        public void OnActionExecuting(ActionExecutingContext context) { }

        public void OnActionExecuted(ActionExecutedContext context)
        {
            if (context.Exception is HttpResponseException httpResponseException)
            {
                context.Result = new ObjectResult(new ProblemDetails
                {
                    Status = (int)httpResponseException.StatusCode,
                    Type = httpResponseException.ProblemDetailsType ?? "https://tools.ietf.org/html/rfc7231#section-6.6.1",
                    Title = httpResponseException.ProblemDetailsTitle ?? "An error occurred",
                    Detail = httpResponseException.Message
                })
                {
                    StatusCode = (int)httpResponseException.StatusCode
                };
                context.ExceptionHandled = true;
            }
            else if (context.Result is ObjectResult objectResult && objectResult.Value is Result result)
            {
                if (!result.IsSuccess)
                {
                    context.Result = new ObjectResult(new ProblemDetails
                    {
                        Status = result.StatusCode,
                        Title = "Bad Request",
                        Detail = result.Error
                    })
                    {
                        StatusCode = result.StatusCode
                    };
                }
            }
            else if (context.Result is ObjectResult objectResultWithValue && objectResultWithValue.Value is Result<ServerReservationDto> resultWithValue)
            {
                if (!resultWithValue.IsSuccess)
                {
                    context.Result = new ObjectResult(new ProblemDetails
                    {
                        Status = resultWithValue.StatusCode,
                        Title = "Bad Request",
                        Detail = resultWithValue.Error
                    })
                    {
                        StatusCode = resultWithValue.StatusCode
                    };
                }
            }
        }
    }

    // HttpTenantContext implementation (from Shared.Core, but needs HttpContextAccessor)
    public class HttpTenantContext : ITenantContext
    {
        private readonly IHttpContextAccessor _httpContextAccessor;

        public HttpTenantContext(IHttpContextAccessor httpContextAccessor)
        {
            _httpContextAccessor = httpContextAccessor;
        }

        public Guid TenantId => GetClaimValue(ClaimTypes.GroupSid); // Using GroupSid for TenantId
        public Guid CustomerId => GetClaimValue(ClaimTypes.NameIdentifier); // Using NameIdentifier for CustomerId
        public string UserId => _httpContextAccessor.HttpContext?.User?.FindFirst(ClaimTypes.Name)?.Value ?? string.Empty;

        private Guid GetClaimValue(string claimType)
        {
            var claimValue = _httpContextAccessor.HttpContext?.User?.FindFirst(claimType)?.Value;
            if (Guid.TryParse(claimValue, out var guid))
            {
                return guid;
            }
            return Guid.Empty;
        }
    }
}

// --- Integration Tests ---
namespace IntegrationTests
{
    using ApiProject; // Use the API project's types

    public class CustomWebApplicationFactory<TProgram> : WebApplicationFactory<TProgram> where TProgram : class
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.ConfigureTestServices(services =>
            {
                // Remove the existing AppDbContext registration
                services.RemoveAll(typeof(DbContextOptions<AppDbContext>));
                services.RemoveAll(typeof(AppDbContext));

                // Add AppDbContext using an in-memory database with a unique name for isolation
                services.AddDbContext<AppDbContext>(options =>
                {
                    options.UseInMemoryDatabase($"InMemoryDbForTesting_{Guid.NewGuid()}");
                });

                // Build the service provider to get the DbContext instance
                var sp = services.BuildServiceProvider();
                using (var scope = sp.CreateScope())
                {
                    var scopedServices = scope.ServiceProvider;
                    var db = scopedServices.GetRequiredService<AppDbContext>();
                    var logger = scopedServices.GetRequiredService<ILogger<CustomWebApplicationFactory<TProgram>>>();

                    // Ensure the database is created and empty
                    db.Database.EnsureDeleted();
                    db.Database.EnsureCreated();

                    try
                    {
                        // Seed the database if necessary (e.g., for lookup data)
                        // No seeding needed for these tests as we create data within tests.
                    }
                    catch (Exception ex)
                    {
                        logger.LogError(ex, "An error occurred seeding the database with test messages. Error: {Message}", ex.Message);
                    }
                }
            });
        }
    }

    public class ServerReservationIntegrationTests : IClassFixture<CustomWebApplicationFactory<Program>>
    {
        private readonly CustomWebApplicationFactory<Program> _factory;
        private readonly JsonSerializerOptions _jsonOptions;

        public ServerReservationIntegrationTests(CustomWebApplicationFactory<Program> factory)
        {
            _factory = factory;
            _jsonOptions = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        }

        private HttpClient CreateClientWithAuth(Guid tenantId, Guid customerId, string userId = "testuser")
        {
            var client = _factory.CreateClient();
            // Simulate JWT token for testing. In a real app, you'd generate a real JWT.
            // For integration tests, we can directly set the claims.
            var claims = new List<Claim>
            {
                new Claim(ClaimTypes.Name, userId),
                new Claim(ClaimTypes.GroupSid, tenantId.ToString()), // TenantId
                new Claim(ClaimTypes.NameIdentifier, customerId.ToString()) // CustomerId
            };
            var identity = new ClaimsIdentity(claims, JwtBearerDefaults.AuthenticationScheme);
            var principal = new ClaimsPrincipal(identity);

            // Use a custom TestServer setup to inject the principal
            // This is a common pattern for integration tests to simulate authentication
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(JwtBearerDefaults.AuthenticationScheme, "dummy_token");
            client.SetFakeBearerToken(principal); // This is a helper method from Microsoft.AspNetCore.TestHost

            return client;
        }

        // Helper extension method for setting fake bearer token
        // This would typically be in a test utility file
        public static class HttpClientExtensions
        {
            public static void SetFakeBearerToken(this HttpClient client, ClaimsPrincipal principal)
            {
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
                    JwtBearerDefaults.AuthenticationScheme,
                    "dummy_token" // The actual token value doesn't matter much for TestServer, as we inject the principal directly
                );

                // This is the key part for TestServer: injecting the principal into the HttpContext
                client.DefaultRequestHeaders.Add("X-Test-Claims-Principal", JsonSerializer.Serialize(principal.Claims.Select(c => new { c.Type, c.Value })));
            }
        }

        // Override the TestServer's HttpContext creation to inject the ClaimsPrincipal
        protected override IWebHostBuilder CreateWebHostBuilder()
        {
            return base.CreateWebHostBuilder()
                .ConfigureServices(services =>
                {
                    services.AddSingleton<IHttpContextAccessor, HttpContextAccessor>();
                    services.AddTransient<IStartupFilter, AutoFakeAuthStartupFilter>();
                });
        }

        private class AutoFakeAuthStartupFilter : IStartupFilter
        {
            public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
            {
                return app =>
                {
                    app.Use((context, nextMiddleware) =>
                    {
                        if (context.Request.Headers.TryGetValue("X-Test-Claims-Principal", out var claimsJson))
                        {
                            var claimsData = JsonSerializer.Deserialize<List<dynamic>>(claimsJson.First());
                            var claims = claimsData.Select(c => new Claim(c.Type.ToString(), c.Value.ToString()));
                            var identity = new ClaimsIdentity(claims, JwtBearerDefaults.AuthenticationScheme);
                            context.User = new ClaimsPrincipal(identity);
                        }
                        return nextMiddleware();
                    });
                    next(app);
                };
            }
        }


        [Fact]
        public async Task CreateReservation_ValidRequest_ReturnsCreatedAndSavesToDb()
        {
            // Arrange
            var tenantId = Guid.NewGuid();
            var customerId = Guid.NewGuid();
            var client = CreateClientWithAuth(tenantId, customerId);
            var idempotencyKey = Guid.NewGuid().ToString();
            var request = new CreateServerReservationRequest(idempotencyKey, "STANDARD_CPU_HIGH_RAM", 8, 32);
            var content = new StringContent(JsonSerializer.Serialize(request), Encoding.UTF8, "application/json");
            content.Headers.Add("X-Idempotency-Key", idempotencyKey);

            // Act
            var response = await client.PostAsync("/api/server-reservations", content);

            // Assert
            response.StatusCode.Should().Be(HttpStatusCode.Created);
            var responseString = await response.Content.ReadAsStringAsync();
            var reservationDto = JsonSerializer.Deserialize<ServerReservationDto>(responseString, _jsonOptions);

            reservationDto.Should().NotBeNull();
            reservationDto!.Id.Should().NotBeEmpty();
            reservationDto.TenantId.Should().Be(tenantId);
            reservationDto.CustomerId.Should().Be(customerId);
            reservationDto.IdempotencyKey.Should().Be(idempotencyKey);
            reservationDto.ServerSpecCode.Should().Be("STANDARD_CPU_HIGH_RAM");
            reservationDto.CpuCores.Should().Be(8);
            reservationDto.RamGb.Should().Be(32);
            reservationDto.Status.Should().Be(ReservationStatus.Reserved.ToString());

            // Verify full pipeline: Database persistence
            using (var scope = _factory.Services.CreateScope())
            {
                var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var savedReservation = await dbContext.ServerReservations.FirstOrDefaultAsync(r => r.Id == reservationDto.Id);

                savedReservation.Should().NotBeNull();
                savedReservation!.TenantId.Should().Be(tenantId);
                savedReservation.CustomerId.Should().Be(customerId);
                savedReservation.IdempotencyKey.Should().Be(idempotencyKey);
                savedReservation.ServerSpecCode.Should().Be("STANDARD_CPU_HIGH_RAM");
                savedReservation.CpuCores.Should().Be(8);
                savedReservation.RamGb.Should().Be(32);
                savedReservation.Status.Should().Be(ReservationStatus.Reserved);

                var processedWebhook = await dbContext.ProcessedWebhooks.FirstOrDefaultAsync(wh => wh.EventId == idempotencyKey);
                processedWebhook.Should().NotBeNull();
                processedWebhook!.Status.Should().Be("Processed");
            }
        }

        [Fact]
        public async Task CreateReservation_MissingIdempotencyKeyHeader_ReturnsBadRequest()
        {
            // Arrange
            var tenantId = Guid.NewGuid();
            var customerId = Guid.NewGuid();
            var client = CreateClientWithAuth(tenantId, customerId);
            var request = new CreateServerReservationRequest(Guid.NewGuid().ToString(), "STANDARD_CPU_HIGH_RAM", 8, 32);
            var content = new StringContent(JsonSerializer.Serialize(request), Encoding.UTF8, "application/json");
            // Missing X-Idempotency-Key header

            // Act
            var response = await client.PostAsync("/api/server-reservations", content);

            // Assert
            response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            var problemDetails = JsonSerializer.Deserialize<ProblemDetails>(await response.Content.ReadAsStringAsync(), _jsonOptions);
            problemDetails!.Detail.Should().Contain("X-Idempotency-Key header is required.");
        }

        [Fact]
        public async Task CreateReservation_InvalidRequestData_ReturnsBadRequestWithValidationErrors()