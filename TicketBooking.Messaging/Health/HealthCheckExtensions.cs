using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace TicketBooking.Messaging.Health;

/// <summary>
/// Tiện ích mở rộng đăng ký endpoint /health trả JSON có cấu trúc cho các dịch vụ .NET (Chapter 08).
/// </summary>
public static class HealthCheckExtensions
{
    public static IEndpointConventionBuilder MapJsonHealthCheck(
        this WebApplication app,
        string serviceName,
        string pattern = "/health")
    {
        return app.MapHealthChecks(pattern, new HealthCheckOptions
        {
            ResponseWriter = async (context, report) =>
            {
                context.Response.ContentType = "application/json; charset=utf-8";

                var payload = new
                {
                    service = serviceName,
                    status = report.Status.ToString(),
                    pid = Environment.ProcessId,
                    totalDurationMs = Math.Round(report.TotalDuration.TotalMilliseconds, 2),
                    timestamp = DateTimeOffset.UtcNow,
                    checks = report.Entries.Select(entry => new
                    {
                        name = entry.Key,
                        status = entry.Value.Status.ToString(),
                        description = entry.Value.Description,
                        durationMs = Math.Round(entry.Value.Duration.TotalMilliseconds, 2)
                    })
                };

                await context.Response.WriteAsync(JsonSerializer.Serialize(payload));
            }
        });
    }
}
