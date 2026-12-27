using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using TicketBooking.Contracts.Messaging;

namespace TicketBooking.Messaging.RabbitMq;

/// <summary>
/// Publisher phát sự kiện lên Topic Exchange bền vững của RabbitMQ (Chapter 07).
/// </summary>
public sealed class RabbitMqTopicEventPublisher
{
    private readonly RabbitMqConnectionProvider _connectionProvider;
    private readonly ILogger<RabbitMqTopicEventPublisher> _logger;

    public RabbitMqTopicEventPublisher(
        RabbitMqConnectionProvider connectionProvider,
        ILogger<RabbitMqTopicEventPublisher> logger)
    {
        _connectionProvider = connectionProvider;
        _logger = logger;
    }

    public async Task PublishLifecycleEventAsync(
        string routingKey,
        BookingLifecycleEvent lifecycleEvent,
        CancellationToken cancellationToken)
    {
        var connection = await _connectionProvider.GetOrCreateConnectionAsync(cancellationToken);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: cancellationToken);
        await PublishLifecycleEventAsync(channel, routingKey, lifecycleEvent, cancellationToken);
    }

    public async Task PublishLifecycleEventAsync(
        IChannel channel,
        string routingKey,
        BookingLifecycleEvent lifecycleEvent,
        CancellationToken cancellationToken)
    {
        var exchange = _connectionProvider.Options.EventsExchange;

        await channel.ExchangeDeclareAsync(
            exchange: exchange,
            type: ExchangeType.Topic,
            durable: true,
            autoDelete: false,
            arguments: null,
            cancellationToken: cancellationToken);

        var body = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(lifecycleEvent));
        var properties = new BasicProperties
        {
            ContentType = "application/json",
            MessageId = lifecycleEvent.MessageEventId.ToString("D"),
            Type = lifecycleEvent.EventType,
            Persistent = true
        };

        await channel.BasicPublishAsync(
            exchange: exchange,
            routingKey: routingKey,
            mandatory: false,
            basicProperties: properties,
            body: body,
            cancellationToken: cancellationToken);

        _logger.LogInformation(
            "[EventBus Publisher] Đã phát sự kiện {EventType} v{Version} (EventId={MessageEventId}, BookingId={BookingId}) tới Exchange '{Exchange}' với RoutingKey='{RoutingKey}'.",
            lifecycleEvent.EventType,
            lifecycleEvent.Version,
            lifecycleEvent.MessageEventId,
            lifecycleEvent.BookingId,
            exchange,
            routingKey);
    }

    public async Task<(bool Success, string? ErrorMessage)> TryPublishLifecycleEventAsync(
        string routingKey,
        BookingLifecycleEvent lifecycleEvent,
        CancellationToken cancellationToken)
    {
        try
        {
            await PublishLifecycleEventAsync(routingKey, lifecycleEvent, cancellationToken);
            return (true, null);
        }
        catch (BrokerUnreachableException ex)
        {
            _logger.LogWarning(ex, "[EventBus Publisher] RabbitMQ không khả dụng khi phát sự kiện {EventType}.", lifecycleEvent.EventType);
            return (false, "Event Bus RabbitMQ tạm thời không khả dụng.");
        }
        catch (Exception ex) when (ex is OperationInterruptedException or TimeoutException or IOException)
        {
            _logger.LogWarning(ex, "[EventBus Publisher] Lỗi phát sự kiện {EventType} cho Booking={BookingId}.", lifecycleEvent.EventType, lifecycleEvent.BookingId);
            return (false, "Không thể phát sự kiện lên Event Bus.");
        }
    }
}
