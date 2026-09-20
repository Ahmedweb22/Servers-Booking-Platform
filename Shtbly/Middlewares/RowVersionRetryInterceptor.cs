using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Shtbly.Middlewares
{
    /// <summary>
    /// EF Core SaveChanges interceptor that detects DbUpdateConcurrencyException
    /// and logs telemetry on RowVersion collisions. Provides automatic retry extensions.
    /// </summary>
    public class RowVersionRetryInterceptor : SaveChangesInterceptor
    {
        private readonly ILogger<RowVersionRetryInterceptor>? _logger;

        public RowVersionRetryInterceptor(ILogger<RowVersionRetryInterceptor>? logger = null)
        {
            _logger = logger;
        }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }

        public override async ValueTask<int> SavedChangesAsync(
            SaveChangesCompletedEventData eventData,
            int result,
            CancellationToken cancellationToken = default)
        {
            return await base.SavedChangesAsync(eventData, result, cancellationToken);
        }

        public override Task SaveChangesFailedAsync(
            DbContextErrorEventData eventData,
            CancellationToken cancellationToken = default)
        {
            if (eventData.Exception is DbUpdateConcurrencyException concurrencyEx)
            {
                _logger?.LogWarning(
                    concurrencyEx,
                    "⚠️ [OPTIMISTIC CONCURRENCY COLLISION] DbUpdateConcurrencyException detected on {Count} entries. Concurrency token RowVersion mismatch.",
                    concurrencyEx.Entries.Count
                );

                foreach (var entry in concurrencyEx.Entries)
                {
                    _logger?.LogWarning(
                        "Collided Entity: {EntityName}, State: {State}",
                        entry.Metadata.Name,
                        entry.State
                    );
                }
            }

            return base.SaveChangesFailedAsync(eventData, cancellationToken);
        }
    }

    /// <summary>
    /// Extensions for automatic retry on DbUpdateConcurrencyException with exponential jitter.
    /// </summary>
    public static class DbContextConcurrencyExtensions
    {
        public static async Task<int> SaveChangesWithConcurrencyRetryAsync(
            this DbContext context,
            int maxRetries = 3,
            ILogger? logger = null,
            CancellationToken ct = default)
        {
            var random = new Random();
            for (int attempt = 1; attempt <= maxRetries; attempt++)
            {
                try
                {
                    return await context.SaveChangesAsync(ct);
                }
                catch (DbUpdateConcurrencyException ex) when (attempt < maxRetries)
                {
                    int delayMs = (int)(Math.Pow(2, attempt) * 25) + random.Next(10, 50);
                    logger?.LogWarning(
                        ex,
                        "Concurrency collision on attempt {Attempt}/{MaxRetries}. Reloading entity values and retrying in {DelayMs}ms...",
                        attempt,
                        maxRetries,
                        delayMs
                    );

                    foreach (var entry in ex.Entries)
                    {
                        await entry.ReloadAsync(ct);
                    }

                    await Task.Delay(delayMs, ct);
                }
            }

            return await context.SaveChangesAsync(ct);
        }
    }
}
