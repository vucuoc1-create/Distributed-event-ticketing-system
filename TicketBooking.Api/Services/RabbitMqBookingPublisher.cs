using System.Text;
using System.Text.Json;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using TicketBooking.Contracts.Messaging;
using TicketBooking.Messaging.RabbitMq;

namespace TicketBooking.Api.Services;

/// <summary>
/// Xuất bản công việc vào hàng đợi Worker (Chapter 06) và phát sự kiện BookingCreated lên Topic Exchange (Chapter 07).
/// </summary>
public sealed class RabbitMqBookingPublisher
{
    private readonly RabbitMqConnectionProvider _connectionProvider;
    private readonly RabbitMqTopicEventPublisher _eventPublisher;
    private readonly ILogger<RabbitMqBookingPublisher> _logger;

    public RabbitMqBookingPublisher(
        RabbitMqConnectionProvider connectionProvider,
        RabbitMqTopicEventPublisher eventPublisher,
        ILogger<RabbitMqBookingPublisher> logger)
    {
        _connectionProvider = connectionProvider;
        _eventPublisher = eventPublisher;
        _logger = logger;
    }

    public async Task<(bool Success, string? ErrorMessage)> TryPublishBookingCreatedAsync(
        BookingJobMessage job,
        BookingLifecycleEvent createdEvent,
        CancellationToken cancellationToken)
    {
        try
        {
            var connection = await _connectionProvider.GetOrCreateConnectionAsync(cancellationToken);
            await using var channel = await connection.CreateChannelAsync(cancellationToken: cancellationToken);

            var queueName = _connectionProvider.Options.QueueName;

            await channel.QueueDeclareAsync(
                queue: queueName,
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
                Type = nameof(BookingJobMessage),
                Persistent = true
            };

            await channel.BasicPublishAsync(
                exchange: string.Empty,
                routingKey: queueName,
                mandatory: false,
                basicProperties: properties,
                body: payload,
                cancellationToken: cancellationToken);

            // Phát sự kiện BookingCreated lên Topic Exchange cho các subscriber (vd: Analytics)
            await _eventPublisher.PublishLifecycleEventAsync(
                channel,
                MessagingNames.BookingCreatedRoutingKey,
                createdEvent,
                cancellationToken);

            _logger.LogInformation(
                "[RabbitMQ Producer] Đã đẩy job vào '{Queue}' và phát sự kiện '{RoutingKey}' cho Booking={BookingId}.",
                queueName, MessagingNames.BookingCreatedRoutingKey, job.BookingId);

            return (true, null);
        }
        catch (BrokerUnreachableException ex)
        {
            _logger.LogWarning(ex,
                "[RabbitMQ Producer] Không thể kết nối RabbitMQ tại {Host}:{Port}.",
                _connectionProvider.Options.HostName, _connectionProvider.Options.Port);
            return (false, "Hàng đợi RabbitMQ tạm thời không khả dụng. Vui lòng thử lại sau.");
        }
        catch (Exception ex) when (ex is OperationInterruptedException or TimeoutException or IOException)
        {
            _logger.LogWarning(ex,
                "[RabbitMQ Producer] Lỗi giao tiếp RabbitMQ khi gửi Booking={BookingId}.",
                job.BookingId);
            return (false, "Không thể gửi yêu cầu đặt vé vào RabbitMQ.");
        }
    }
}
