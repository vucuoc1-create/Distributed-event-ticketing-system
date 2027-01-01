using Microsoft.Extensions.Diagnostics.HealthChecks;
using TicketBooking.Messaging.RabbitMq;

namespace TicketBooking.Messaging.Health;

/// <summary>
/// Kiểm tra trạng thái kết nối tới RabbitMQ để phục vụ endpoint /health.
/// Trả về Degraded khi RabbitMQ tạm mất kết nối để tách lỗi hạ tầng trung gian khỏi API đọc.
/// </summary>
public sealed class RabbitMqHealthCheck : IHealthCheck
{
    private readonly RabbitMqConnectionProvider _connectionProvider;

    public RabbitMqHealthCheck(RabbitMqConnectionProvider connectionProvider)
    {
        _connectionProvider = connectionProvider;
    }

    public Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        if (_connectionProvider.IsConnected)
        {
            return Task.FromResult(HealthCheckResult.Healthy(
                $"Đã kết nối RabbitMQ tại {_connectionProvider.Options.HostName}:{_connectionProvider.Options.Port}."));
        }

        return Task.FromResult(HealthCheckResult.Degraded(
            $"Chưa có kết nối mở tới RabbitMQ tại {_connectionProvider.Options.HostName}:{_connectionProvider.Options.Port}."));
    }
}
