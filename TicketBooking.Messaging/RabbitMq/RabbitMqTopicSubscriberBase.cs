using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;
using TicketBooking.Contracts.Messaging;
using TicketBooking.Messaging.Options;

namespace TicketBooking.Messaging.RabbitMq;

/// <summary>
/// Lớp nền tảng cho các Subscriber đăng ký Topic Exchange của RabbitMQ:
/// tự động kết nối lại, khai báo queue bền vững riêng, khử trùng lặp idempotent theo MessageEventId và manual ACK.
/// </summary>
public abstract class RabbitMqTopicSubscriberBase : BackgroundService
{
    private readonly RabbitMqOptions _options;
    private readonly RabbitMqConnectionProvider? _connectionProvider;
    private readonly ILogger _logger;
    private readonly ConcurrentDictionary<Guid, byte> _processedEventIds = new();
    private long _processedCount;

    protected RabbitMqTopicSubscriberBase(
        IOptions<RabbitMqOptions> options,
        ILogger logger,
        RabbitMqConnectionProvider? connectionProvider = null)
    {
        _options = options.Value;
        _logger = logger;
        _connectionProvider = connectionProvider;
    }

    protected abstract string SubscriberName { get; }
    protected abstract string QueueName { get; }
    protected abstract IReadOnlyCollection<string> BindingRoutingKeys { get; }

    protected abstract Task HandleEventAsync(
        BookingLifecycleEvent lifecycleEvent,
        string routingKey,
        CancellationToken cancellationToken);

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation(
            "[{Subscriber}] Đang thực hiện graceful shutdown (PID={Pid}, ProcessedEvents={ProcessedCount})...",
            SubscriberName, Environment.ProcessId, Interlocked.Read(ref _processedCount));
        await base.StopAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var retryDelay = TimeSpan.FromSeconds(Math.Max(1, _options.RetryConnectDelaySeconds));

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunSubscribeLoopAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (BrokerUnreachableException ex)
            {
                _logger.LogWarning(
                    ex,
                    "[{Subscriber}] Chưa kết nối được RabbitMQ tại {Host}:{Port}. Thử lại sau {DelaySeconds}s...",
                    SubscriberName, _options.HostName, _options.Port, retryDelay.TotalSeconds);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "[{Subscriber}] Phiên nhận sự kiện gặp lỗi. Khởi tạo lại sau {DelaySeconds}s...",
                    SubscriberName, retryDelay.TotalSeconds);
            }

            await Task.Delay(retryDelay, stoppingToken);
        }

        _logger.LogInformation("[{Subscriber}] Đã dừng subscriber.", SubscriberName);
    }

    private async Task RunSubscribeLoopAsync(CancellationToken stoppingToken)
    {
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

        await using var connection = await factory.CreateConnectionAsync(stoppingToken);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);

        await channel.ExchangeDeclareAsync(
            exchange: _options.EventsExchange,
            type: ExchangeType.Topic,
            durable: true,
            autoDelete: false,
            arguments: null,
            cancellationToken: stoppingToken);

        await channel.QueueDeclareAsync(
            queue: QueueName,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: null,
            cancellationToken: stoppingToken);

        foreach (var routingKey in BindingRoutingKeys)
        {
            await channel.QueueBindAsync(
                queue: QueueName,
                exchange: _options.EventsExchange,
                routingKey: routingKey,
                arguments: null,
                cancellationToken: stoppingToken);
        }

        await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: 1, global: false, cancellationToken: stoppingToken);

        var connectionClosedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.ConnectionShutdownAsync += (_, args) =>
        {
            _connectionProvider?.ReportSubscriberConnection(false);
            _logger.LogWarning("[{Subscriber}] Kết nối RabbitMQ đóng: {Reason}", SubscriberName, args.ReplyText);
            connectionClosedTcs.TrySetResult();
            return Task.CompletedTask;
        };

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += async (_, eventArgs) =>
        {
            await ProcessDeliveryAsync(channel, eventArgs, stoppingToken);
        };

        await channel.BasicConsumeAsync(
            queue: QueueName,
            autoAck: false,
            consumer: consumer,
            cancellationToken: stoppingToken);

        _connectionProvider?.ReportSubscriberConnection(true);
        _logger.LogInformation(
            "[{Subscriber}] Đang lắng nghe Queue '{Queue}' gắn Exchange '{Exchange}' với keys [{Keys}].",
            SubscriberName, QueueName, _options.EventsExchange, string.Join(", ", BindingRoutingKeys));

        using var registration = stoppingToken.Register(() => connectionClosedTcs.TrySetResult());
        await connectionClosedTcs.Task;
        _connectionProvider?.ReportSubscriberConnection(false);
    }

    private async Task ProcessDeliveryAsync(
        IChannel channel,
        BasicDeliverEventArgs eventArgs,
        CancellationToken stoppingToken)
    {
        var deliveryTag = eventArgs.DeliveryTag;
        BookingLifecycleEvent? lifecycleEvent;

        try
        {
            var json = Encoding.UTF8.GetString(eventArgs.Body.Span);
            lifecycleEvent = JsonSerializer.Deserialize<BookingLifecycleEvent>(json);
        }
        catch (JsonException ex)
        {
            _logger.LogError(ex, "[{Subscriber}] Sự kiện JSON không hợp lệ (DeliveryTag={DeliveryTag}). Bỏ qua.", SubscriberName, deliveryTag);
            await channel.BasicNackAsync(deliveryTag, multiple: false, requeue: false, cancellationToken: stoppingToken);
            return;
        }

        if (lifecycleEvent is null)
        {
            await channel.BasicNackAsync(deliveryTag, multiple: false, requeue: false, cancellationToken: stoppingToken);
            return;
        }

        // Khử trùng lặp idempotent theo MessageEventId (Chapter 07 - Listing 7.6)
        if (!_processedEventIds.TryAdd(lifecycleEvent.MessageEventId, 0))
        {
            _logger.LogInformation(
                "[{Subscriber}] Bỏ qua sự kiện trùng lặp EventId={MessageEventId} ({EventType}).",
                SubscriberName, lifecycleEvent.MessageEventId, lifecycleEvent.EventType);
            await channel.BasicAckAsync(deliveryTag, multiple: false, cancellationToken: stoppingToken);
            return;
        }

        try
        {
            using var scope = _logger.BeginScope(new Dictionary<string, object>
            {
                ["CorrelationId"] = string.IsNullOrWhiteSpace(lifecycleEvent.CorrelationId)
                    ? lifecycleEvent.MessageEventId.ToString("N")[..12]
                    : lifecycleEvent.CorrelationId
            });

            await HandleEventAsync(lifecycleEvent, eventArgs.RoutingKey, stoppingToken);
            Interlocked.Increment(ref _processedCount);
            await channel.BasicAckAsync(deliveryTag, multiple: false, cancellationToken: stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            _processedEventIds.TryRemove(lifecycleEvent.MessageEventId, out _);
        }
        catch (Exception ex)
        {
            _processedEventIds.TryRemove(lifecycleEvent.MessageEventId, out _);
            _logger.LogWarning(
                ex,
                "[{Subscriber}] Lỗi xử lý sự kiện EventId={MessageEventId}. Trả lại hàng đợi (requeue=true).",
                SubscriberName, lifecycleEvent.MessageEventId);
            await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
            await channel.BasicNackAsync(deliveryTag, multiple: false, requeue: true, cancellationToken: stoppingToken);
        }
    }
}
