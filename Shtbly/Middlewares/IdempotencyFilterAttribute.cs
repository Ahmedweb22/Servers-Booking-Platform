using System;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Shtbly.Middlewares
{
    /// <summary>
    /// Enforces idempotency on critical mutation endpoints (bookings, payments, checkout).
    /// Inspects the X-Idempotency-Key header, prevents duplicate in-flight requests,
    /// and returns cached responses for 24 hours to prevent double-charging.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, AllowMultiple = false, Inherited = true)]
    public class RequireIdempotencyKeyAttribute : Attribute, IAsyncActionFilter
    {
        public const string HeaderName = "X-Idempotency-Key";
        private readonly int _ttlHours;

        public RequireIdempotencyKeyAttribute(int ttlHours = 24)
        {
            _ttlHours = ttlHours;
        }

        public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            var httpContext = context.HttpContext;
            var logger = httpContext.RequestServices.GetService<ILogger<RequireIdempotencyKeyAttribute>>();
            var cache = httpContext.RequestServices.GetService<IMemoryCache>();

            // Check for header
            if (!httpContext.Request.Headers.TryGetValue(HeaderName, out var keyValues) || string.IsNullOrWhiteSpace(keyValues))
            {
                // In development / testing or form post without header, allow bypass if not JSON/API
                bool isApi = httpContext.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase) ||
                             httpContext.Request.Headers["Accept"].ToString().Contains("application/json");

                if (isApi)
                {
                    context.Result = new BadRequestObjectResult(new ProblemDetails
                    {
                        Title = "Missing Idempotency Key",
                        Status = (int)HttpStatusCode.BadRequest,
                        Detail = $"The '{HeaderName}' header is required for this mutation endpoint to prevent duplicate transactions."
                    });
                    return;
                }
                else
                {
                    // For standard Razor/MVC form submissions, proceed normally
                    await next();
                    return;
                }
            }

            string idempotencyKey = $"idemp:{keyValues.ToString().Trim()}";

            if (cache != null)
            {
                if (cache.TryGetValue(idempotencyKey, out object? cachedValue))
                {
                    if (cachedValue is IdempotencyRecord record)
                    {
                        if (record.IsProcessing)
                        {
                            logger?.LogWarning("Concurrent in-flight duplicate request detected for idempotency key {Key}", idempotencyKey);
                            context.Result = new ConflictObjectResult(new ProblemDetails
                            {
                                Title = "Request Already In-Flight",
                                Status = (int)HttpStatusCode.Conflict,
                                Detail = "A request with this idempotency key is currently processing. Please wait for it to complete."
                            });
                            return;
                        }

                        logger?.LogInformation("Returning cached idempotent response for key {Key}", idempotencyKey);
                        httpContext.Response.Headers["X-Cache"] = "HIT-IDEMPOTENT";
                        context.Result = new ContentResult
                        {
                            StatusCode = record.StatusCode,
                            ContentType = record.ContentType ?? "application/json",
                            Content = record.Body
                        };
                        return;
                    }
                }

                // Mark in-flight
                cache.Set(idempotencyKey, new IdempotencyRecord { IsProcessing = true }, TimeSpan.FromMinutes(2));
            }

            // Execute action
            var executedContext = await next();

            // Cache result if successful
            if (cache != null && executedContext.Result is ObjectResult objResult)
            {
                var bodyJson = JsonSerializer.Serialize(objResult.Value);
                var record = new IdempotencyRecord
                {
                    IsProcessing = false,
                    StatusCode = objResult.StatusCode ?? 200,
                    ContentType = "application/json",
                    Body = bodyJson
                };
                cache.Set(idempotencyKey, record, TimeSpan.FromHours(_ttlHours));
            }
        }

        private class IdempotencyRecord
        {
            public bool IsProcessing { get; set; }
            public int StatusCode { get; set; }
            public string? ContentType { get; set; }
            public string? Body { get; set; }
        }
    }
}
