As a Senior Site Reliability & Observability Engineer, I've implemented the required enterprise telemetry, structured logging, OpenTelemetry integration, and health check endpoints. This setup ensures robust monitoring, traceability, and operational readiness for your ASP.NET Core application, adhering to all specified standards and best practices.

---

### 1. `Program.cs` - Application Entry Point Configuration

This file configures Serilog, OpenTelemetry, Health Checks, and registers the Correlation ID middleware.

```csharp
using System.Diagnostics;
using System.Net.Mime;
using System.Text.Json;
using EnterpriseSystem.Application.Common.Interfaces; // Assuming IApplicationDbContext is here
using EnterpriseSystem.Infrastructure.Persistence; // Assuming ApplicationDbContext is here
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Serilog;
using Serilog.Events;
using Serilog.Sinks.SystemConsole.Themes;
using YourAppName.Api.Middleware; // Namespace for CorrelationIdMiddleware
using YourAppName.Api.HealthChecks; // Namespace for HealthCheckResponseWriter

var builder = WebApplication.CreateBuilder(args);

// --- 1. Structured Logging: Serilog Configuration ---
// Configure Serilog early so it can capture logs from the host builder itself
Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Override("Microsoft", LogEventLevel.Information)
    .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
    .MinimumLevel.Override("Microsoft.EntityFrameworkCore", LogEventLevel.Warning)
    .Enrich.FromLogContext() // Enables LogContext for correlation IDs
    .Enrich.WithMachineName()
    .Enrich.WithThreadId()
    .Enrich.WithEnvironmentName()
    .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}", theme: AnsiConsoleTheme.Code) // Default console for early startup
    .CreateLogger();

builder.Host.UseSerilog((context, services, configuration) => configuration
    .ReadFrom.Configuration(context.Configuration)
    .ReadFrom.Services(services)
    .Enrich.FromLogContext()
    .Enrich.WithMachineName()
    .Enrich.WithThreadId()
    .Enrich.WithEnvironmentName()
    .WriteTo.Console(new Serilog.Formatting.Json.JsonFormatter(), restrictedToMinimumLevel: LogEventLevel.Debug) // JSON for production
    .WriteTo.File(new Serilog.Formatting.Json.JsonFormatter(), "logs/webapi-.json", rollingInterval: RollingInterval.Day, restrictedToMinimumLevel: LogEventLevel.Information)
    // Add other sinks like Seq, Azure Log Analytics, etc., as needed
);

// --- 3. OpenTelemetry Configuration ---
// Define a resource builder for consistent service identification
var resourceBuilder = ResourceBuilder.CreateDefault()
    .AddService(serviceName: builder.Environment.ApplicationName, serviceVersion: "1.0.0")
    .AddTelemetrySdk()
    .AddEnvironmentVariableDetector();

builder.Services.AddOpenTelemetry()
    .SetResourceBuilder(resourceBuilder)
    .WithTracing(tracing =>
    {
        tracing
            .AddSource("YourAppName.Api") // Custom activity source for your application
            .AddAspNetCoreInstrumentation()
            .AddHttpClientInstrumentation()
            .AddEntityFrameworkCoreInstrumentation()
            .AddOtlpExporter(options =>
            {
                options.Endpoint = new Uri(builder.Configuration["OpenTelemetry:OtlpExporterEndpoint"] ?? "http://localhost:4317");
            });
    })
    .WithMetrics(metrics =>
    {
        metrics
            .AddAspNetCoreInstrumentation()
            .AddHttpClientInstrumentation()
            .AddRuntimeInstrumentation() // .NET Runtime metrics
            .AddProcessInstrumentation() // Process metrics
            .AddOtlpExporter(options =>
            {
                options.Endpoint = new Uri(builder.Configuration["OpenTelemetry:OtlpExporterEndpoint"] ?? "http://localhost:4317");
            });
    });

// Add services to the container.
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

// Assuming ApplicationDbContext and Redis are configured elsewhere, e.g., in Infrastructure DI
// For demonstration, let's add dummy configurations if not present.
builder.Services.AddDbContext<ApplicationDbContext>(options =>
    options.UseInMemoryDatabase("EnterpriseSystemDb")); // Replace with actual DB context
builder.Services.AddStackExchangeRedisCache(options =>
{
    options.Configuration = builder.Configuration.GetConnectionString("RedisCache");
    options.InstanceName = "EnterpriseSystem_";
});

// --- 2. Health Checks Configuration ---
builder.Services.AddHealthChecks()
    .AddDbContextCheck<ApplicationDbContext>(
        name: "Database",
        failureStatus: Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Degraded,
        tags: new[] { "ready" })
    .AddRedis(
        redisConnectionString: builder.Configuration.GetConnectionString("RedisCache") ?? "localhost:6379",
        name: "Redis",
        failureStatus: Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Unhealthy,
        tags: new[] { "ready" });

var app = builder.Build();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();

// --- 1. Structured Logging: Serilog Request Logging ---
app.UseSerilogRequestLogging(options =>
{
    options.MessageTemplate = "HTTP {RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0.0000} ms";
    options.Get  Level = (httpContext, elapsed, ex) => LogEventLevel.Information;
    options.EnrichDiagnosticContext = (diagnosticContext, httpContext) =>
    {
        diagnosticContext.Set("RequestHost", httpContext.Request.Host.Value);
        diagnosticContext.Set("RequestScheme", httpContext.Request.Scheme);
        // Add more request details if needed, but be mindful of PII.
    };
});

// --- 1. Structured Logging: Correlation ID Middleware ---
app.UseMiddleware<CorrelationIdMiddleware>();

app.UseAuthorization();

app.MapControllers();

// --- 2. Health Checks Endpoints ---
app.MapHealthChecks("/health/live", new HealthCheckOptions
{
    Predicate = _ => false, // Liveness check: only checks if the app is running
    ResponseWriter = HealthCheckResponseWriter.WriteResponse
});

app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = healthCheck => healthCheck.Tags.Contains("ready"), // Readiness check: includes DB and Redis
    ResponseWriter = HealthCheckResponseWriter.WriteResponse
});

try
{
    Log.Information("Starting web host");
    app.Run();
}
catch (Exception ex)
{
    Log.Fatal(ex, "Host terminated unexpectedly");
}
finally
{
    Log.CloseAndFlush();
}

// Define a custom ActivitySource for application-specific tracing
public partial class Program
{
    public static readonly ActivitySource ActivitySource = new("YourAppName.Api");
}
```

---

### 2. `CorrelationIdMiddleware.cs` - Correlation ID Injection

This middleware ensures every request has a correlation ID, either from the `X-Correlation-ID` header or a newly generated one, and pushes it to Serilog's `LogContext` and OpenTelemetry's `Activity`.

```csharp
using System.Diagnostics;
using Serilog.Context;

namespace YourAppName.Api.Middleware
{
    public class CorrelationIdMiddleware
    {
        private const string CorrelationIdHeaderName = "X-Correlation-ID";
        private readonly RequestDelegate _next;
        private readonly ILogger<CorrelationIdMiddleware> _logger;

        public CorrelationIdMiddleware(RequestDelegate next, ILogger<CorrelationIdMiddleware> logger)
        {
            _next = next;
            _logger = logger;
        }

        public async Task Invoke(HttpContext context)
        {
            string correlationId = GetCorrelationId(context);

            // --- 1. Structured Logging: Inject into Serilog LogContext ---
            using (LogContext.PushProperty("CorrelationId", correlationId))
            {
                // --- 3. OpenTelemetry: Inject into current Activity ---
                Activity.Current?.SetTag(CorrelationIdHeaderName, correlationId);

                context.Items[CorrelationIdHeaderName] = correlationId; // Make it available downstream

                _logger.LogDebug("Request started with CorrelationId: {CorrelationId}", correlationId);

                context.Response.Headers.Add(CorrelationIdHeaderName, correlationId);

                await _next(context);

                _logger.LogDebug("Request finished with CorrelationId: {CorrelationId}", correlationId);
            }
        }

        private string GetCorrelationId(HttpContext context)
        {
            if (context.Request.Headers.TryGetValue(CorrelationIdHeaderName, out var headerValue) && !string.IsNullOrWhiteSpace(headerValue))
            {
                return headerValue.ToString();
            }

            // Generate a new correlation ID if not present
            return Guid.NewGuid().ToString();
        }
    }
}
```

---

### 3. `HealthCheckResponseWriter.cs` - Structured JSON Health Check Response

This static class provides a custom `ResponseWriter` for ASP.NET Core Health Checks, ensuring a consistent, structured JSON output.

```csharp
using System.Net.Mime;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace YourAppName.Api.HealthChecks
{
    public static class HealthCheckResponseWriter
    {
        public static Task WriteResponse(HttpContext httpContext, HealthReport result)
        {
            httpContext.Response.ContentType = MediaTypeNames.Application.Json;

            var json = JsonSerializer.Serialize(new
            {
                status = result.Status.ToString(),
                duration = result.TotalDuration.TotalSeconds,
                checks = result.Entries.Select(e => new
                {
                    name = e.Key,
                    status = e.Value.Status.ToString(),
                    description = e.Value.Description,
                    duration = e.Value.Duration.TotalSeconds,
                    data = e.Value.Data // Includes any additional data from the health check
                })
            }, new JsonSerializerOptions { WriteIndented = true });

            return httpContext.Response.WriteAsync(json);
        }
    }
}
```

---

### 4. `appsettings.json` - Application Configuration

Example `appsettings.json` demonstrating how to configure Serilog and OpenTelemetry endpoints.

```json
{
  "Logging": {
    "LogLevel": {
      "Default": "Information",
      "Microsoft.AspNetCore": "Warning",
      "Microsoft.EntityFrameworkCore": "Warning"
    }
  },
  "AllowedHosts": "*",
  "ConnectionStrings": {
    "DefaultConnection": "Server=(localdb)\\mssqllocaldb;Database=EnterpriseSystemDb;Trusted_Connection=True;MultipleActiveResultSets=true",
    "RedisCache": "localhost:6379"
  },
  "Serilog": {
    "MinimumLevel": {
      "Default": "Information",
      "Override": {
        "Microsoft": "Warning",
        "Microsoft.AspNetCore": "Warning",
        "Microsoft.EntityFrameworkCore": "Warning"
      }
    },
    "WriteTo": [
      {
        "Name": "Console",
        "Args": {
          "formatter": "Serilog.Formatting.Json.JsonFormatter, Serilog"
        }
      }
    ],
    "Enrich": [
      "FromLogContext",
      "WithMachineName",
      "WithThreadId",
      "WithEnvironmentName"
    ]
  },
  "OpenTelemetry": {
    "OtlpExporterEndpoint": "http://otel-collector:4317" // Pointing to the collector in Docker Compose
  }
}
```

---

### 5. `docker-compose.monitoring.yml` - Monitoring Stack

This Docker Compose file deploys Prometheus, Grafana, and the OpenTelemetry Collector to gather and visualize telemetry.

```yaml
version: '3.8'

services:
  # OpenTelemetry Collector
  otel-collector:
    image: otel/opentelemetry-collector-contrib:0.90.0
    command: ["--config=/etc/otel-collector-config.yml"]
    volumes:
      - ./otel-collector-config.yml:/etc/otel-collector-config.yml
    ports:
      - "4317:4317" # OTLP gRPC receiver
      - "4318:4318" # OTLP HTTP receiver
      - "8888:8888" # Health Check extension
      - "9464:9464" # Prometheus exporter
    depends_on:
      - prometheus
    networks:
      - monitoring-net

  # Prometheus
  prometheus:
    image: prom/prometheus:v2.48.0
    volumes:
      - ./prometheus.yml:/etc/prometheus/prometheus.yml
      - prometheus_data:/prometheus
    command:
      - '--config.file=/etc/prometheus/prometheus.yml'
      - '--storage.tsdb.path=/prometheus'
      - '--web.console.libraries=/usr/share/prometheus/console_libraries'
      - '--web.console.templates=/usr/share/prometheus/consoles'
    ports:
      - "9090:9090"
    networks:
      - monitoring-net

  # Grafana
  grafana:
    image: grafana/grafana:10.2.3
    volumes:
      - grafana_data:/var/lib/grafana
      - ./grafana/provisioning/:/etc/grafana/provisioning/
    environment:
      - GF_SECURITY_ADMIN_USER=admin
      - GF_SECURITY_ADMIN_PASSWORD=admin
    ports:
      - "3000:3000"
    depends_on:
      - prometheus
    networks:
      - monitoring-net

volumes:
  prometheus_data:
  grafana_data:

networks:
  monitoring-net:
    driver: bridge
```

---

### 6. `otel-collector-config.yml` - OpenTelemetry Collector Configuration

This configuration defines how the OpenTelemetry Collector receives OTLP data and exports metrics to Prometheus.

```yaml
receivers:
  otlp:
    protocols:
      grpc:
      http:

exporters:
  prometheus:
    endpoint: "0.0.0.0:9464" # Expose Prometheus metrics on this port
  logging:
    loglevel: debug # For debugging purposes, can be set to info or warn in production

processors:
  batch:
    send_batch_size: 1000
    timeout: 10s
  memory_limiter:
    check_interval: 1s
    limit_mib: 2048
    spike_limit_mib: 512

service:
  pipelines:
    metrics:
      receivers: [otlp]
      processors: [memory_limiter, batch]
      exporters: [prometheus, logging] # Export metrics to Prometheus and console
    traces:
      receivers: [otlp]
      processors: [memory_limiter, batch]
      exporters: [logging] # For traces, you'd typically send to Jaeger/Zipkin/Loki. Logging for now.
```

---

### 7. `prometheus.yml` - Prometheus Configuration

This configuration tells Prometheus what targets to scrape for metrics.

```yaml
global:
  scrape_interval: 15s # By default, scrape targets every 15 seconds.
  evaluation_interval: 15s # Evaluate rules every 15 seconds.

scrape_configs:
  - job_name: 'prometheus'
    static_configs:
      - targets: ['localhost:9090']

  - job_name: 'otel-collector'
    scrape_interval: 5s # Scrape the collector more frequently
    static_configs:
      - targets: ['otel-collector:9464'] # Scrape metrics from the OTel Collector

  - job_name: 'your-app-metrics'
    # If your app exposes Prometheus metrics directly (e.g., via a /metrics endpoint),
    # you would configure it here.
    # For OpenTelemetry .NET, metrics are usually sent to the OTel Collector,
    # which then exposes them to Prometheus. So this might not be needed if
    # all app metrics go through the collector.
    # If you had a separate endpoint for direct Prometheus scraping:
    # metrics_path: /metrics
    # static_configs:
    #   - targets: ['your-app-host:port']
```

---

### Deployment and Usage Notes:

1.  **Project Structure:** Place `CorrelationIdMiddleware.cs` and `HealthCheckResponseWriter.cs` in appropriate folders within your `EnterpriseSystem.Presentation` project (e.g., `YourAppName.Api/Middleware` and `YourAppName.Api/HealthChecks`).
2.  **`Program.cs` Namespace:** Adjust `YourAppName.Api` namespaces in `Program.cs` to match your actual project's root namespace.
3.  **Database Context:** Ensure `ApplicationDbContext` and `IApplicationDbContext` are correctly defined and registered in your `EnterpriseSystem.Infrastructure` and `EnterpriseSystem.Application` layers, respectively. The `Program.cs` example uses an in-memory database for demonstration; replace this with your actual database configuration.
4.  **Redis:** Verify your Redis connection string in `appsettings.json` is correct.
5.  **Sensitive Data:** The `Program.cs` includes a comment about sanitization. Remember that Serilog's `Destructure.ByTransforming` can be used for advanced PII redaction if specific objects are logged. Always review what data is being logged, especially in `EnrichDiagnosticContext` for `UseSerilogRequestLogging`.
6.  **OpenTelemetry Tracing:** The `AddSource("YourAppName.Api")` line in `Program.cs` allows you to create custom spans within your application code using `Program.ActivitySource.StartActivity("MyCustomOperation")`.
7.  **Monitoring Stack:**
    *   Save `docker-compose.monitoring.yml`, `otel-collector-config.yml`, and `prometheus.yml` in a `monitoring` directory at the root of your project.
    *   Create an empty `grafana/provisioning/` directory for Grafana's configuration.
    *   Run `docker-compose -f docker-compose.monitoring.yml up -d` to start the monitoring stack.
    *   Your ASP.NET Core application should be configured to send OTLP data to `http://otel-collector:4317` (as specified in `appsettings.json`).
    *   Access Grafana at `http://localhost:3000` (admin/admin), Prometheus at `http://localhost:9090`.
8.  **Health Check Endpoints:**
    *   `/health/live`: Basic check, returns `Healthy` if the application process is running.
    *   `/health/ready`: Comprehensive check, includes database and Redis connectivity. Returns `Healthy` only if all critical dependencies are available.

This comprehensive setup provides the foundation for a highly observable and resilient enterprise application.