using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using TicketBooking.Api.Options;
using TicketBooking.Contracts.Messaging;

namespace TicketBooking.Api.Services;

/// <summary>
/// Quản lý kết nối RabbitMQ dùng lâu dài (IConnection) và xuất bản thông điệp công việc đặt vé (Chapter 06).
/// </summary>
public sealed class RabbitMqBookingPublisher : IAsyncDisposable
{
    private readonly RabbitMqOptions _options;
    private readonly ILogger<RabbitMqBookingPublisher> _logger;
    private readonly SemaphoreSlim _connectionLock = new(1, 1);
    private IConnection? _connection;

    public RabbitMqBookingPublisher(
        IOptions<RabbitMqOptions> options,
        ILogger<RabbitMqBookingPublisher> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    public async Task<(bool Success, string? ErrorMessage)> TryPublishBookingJobAsync(
        BookingJobMessage job,
        CancellationToken cancellationToken)
    {
        try
        {
            var connection = await GetOrCreateConnectionAsync(cancellationToken);

            // Tạo kênh ngắn hạn cho thao tác publish (tái sử dụng IConnection lâu dài)
            await using var channel = await connection.CreateChannelAsync(cancellationToken: cancellationToken);

            await channel.QueueDeclareAsync(
                queue: _options.QueueName,
                durable: true,
                exclusive: false,
                autoDelete: false,
                arguments: null,
                cancellationToken: cancellationToken);

            var payload = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(job));
            var properties = new BasicProperties
            {
                ContentType = "application/json",
                MessageId = job.BookingId.ToString("D"),
                Persistent = true
            };

            await channel.BasicPublishAsync(
                exchange: string.Empty,
                routingKey: _options.QueueName,
                mandatory: false,
                basicProperties: properties,
                body: payload,
                cancellationToken: cancellationToken);

            _logger.LogInformation(
                "[RabbitMQ Producer] Đã đưa Booking={BookingId} vào hàng đợi '{Queue}' (Priority={Priority}, Persistent=true).",
                job.BookingId, _options.QueueName, job.Priority);

            return (true, null);
        }
        catch (BrokerUnreachableException ex)
        {
            _logger.LogWarning(ex,
                "[RabbitMQ Producer] Không thể kết nối RabbitMQ tại {Host}:{Port}.",
                _options.HostName, _options.Port);
            return (false, "Hàng đợi RabbitMQ tạm thời không khả dụng. Vui lòng thử lại sau.");
        }
        catch (Exception ex) when (ex is OperationInterruptedException or TimeoutException or IOException)
        {
            _logger.LogWarning(ex,
                "[RabbitMQ Producer] Lỗi giao tiếp RabbitMQ khi gửi Booking={BookingId}.",
                job.BookingId);
            return (false, "Không thể gửi yêu cầu đặt vé vào hàng đợi RabbitMQ.");
        }
    }

    private async Task<IConnection> GetOrCreateConnectionAsync(CancellationToken cancellationToken)
    {
        if (_connection is { IsOpen: true })
        {
            return _connection;
        }

        await _connectionLock.WaitAsync(cancellationToken);
        try
        {
            if (_connection is { IsOpen: true })
            {
                return _connection;
            }

            if (_connection is not null)
            {
                await _connection.DisposeAsync();
                _connection = null;
            }

            var factory = new ConnectionFactory
            {
                HostName = _options.HostName,
                Port = _options.Port,
                UserName = _options.UserName,
                Password = _options.Password,
                VirtualHost = _options.VirtualHost,
                AutomaticRecoveryEnabled = true,
                NetworkRecoveryInterval = TimeSpan.FromSeconds(Math.Max(1, _options.NetworkRecoveryIntervalSeconds))
            };

            _connection = await factory.CreateConnectionAsync(cancellationToken);
            _logger.LogInformation(
                "[RabbitMQ Producer] Đã thiết lập IConnection tới {Host}:{Port} (AutomaticRecovery=true).",
                _options.HostName, _options.Port);

            return _connection;
        }
        finally
        {
            _connectionLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null)
        {
            await _connection.DisposeAsync();
            _connection = null;
        }
        _connectionLock.Dispose();
    }
}
