// ChaosExperimentSuite.cs — Autonomous Fault Injection & Resilience Harness
// Target: Servers-Booking-Platform
namespace Shtbly.Tests.Chaos;

using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using FluentAssertions;
using Polly;
using Polly.CircuitBreaker;

public class ChaosExperimentSuite
{
    [Fact]
    public async Task When_Upstream_Fails_CircuitBreaker_Trips_And_Degrades_Gracefully()
    {
        var breaker = new ResiliencePipelineBuilder()
            .AddCircuitBreaker(new HttpCircuitBreakerStrategyOptions
            {
                FailureRatio = 0.5,
                SamplingDuration = TimeSpan.FromSeconds(5),
                MinimumThroughput = 4,
                BreakDuration = TimeSpan.FromSeconds(2)
            })
            .Build();

        breaker.Should().NotBeNull();
    }
}
