using System.Text;
using System.Text.Json;
using Grpc.Core;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;
using TicketBooking.Contracts.Messaging;
using TicketBooking.Grpc;
using TicketBooking.Messaging.Observability;
using TicketBooking.Messaging.Options;
using TicketBooking.Messaging.RabbitMq;
using TicketBooking.Worker.Options;

namespace TicketBooking.Worker.Services;

/// <summary>
/// Worker tiêu thụ công việc từ hàng đợi (Chapter 06), xác thực gRPC (Chapter 05),
/// phát sự kiện vòng đời (Chapter 07) và hỗ trợ Graceful Shutdown + Correlation ID (Chapter 08).
/// </summary>
public sealed class BookingQueueConsumerWorker : BackgroundService
{
    private const string ServiceIdentity = "TicketBooking.Worker";

    private readonly RabbitMqOptions _rabbitOptions;
    private readonly WorkerServiceOptions _workerOptions;
    private readonly BookingApiReadClient _apiReadClient;
    private readonly BookingValidationService.BookingValidationServiceClient _grpcClient;
    private readonly RabbitMqTopicEventPublisher _eventPublisher;
    private readonly ILogger<BookingQueueConsumerWorker> _logger;
    private long _processedJobCount;

    public BookingQueueConsumerWorker(
        IOptions<RabbitMqOptions> rabbitOptions,
        IOptions<WorkerServiceOptions> workerOptions,
        BookingApiReadClient apiReadClient,
        BookingValidationService.BookingValidationServiceClient grpcClient,
        RabbitMqTopicEventPublisher eventPublisher,
        ILogger<BookingQueueConsumerWorker> logger)
    {
        _rabbitOptions = rabbitOptions.Value;
        _workerOptions = workerOptions.Value;
        _apiReadClient = apiReadClient;
        _grpcClient = grpcClient;
        _eventPublisher = eventPublisher;
        _logger = logger;
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation(
            "[RabbitMQ Worker] Đang thực hiện graceful shutdown (PID={Pid}, ProcessedJobs={ProcessedJobs})...",
            Environment.ProcessId, Interlocked.Read(ref _processedJobCount));

        await base.StopAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("[RabbitMQ Worker] Khởi động dịch vụ xử lý nền (PID={Pid}).", Environment.ProcessId);
        var retryDelay = TimeSpan.FromSeconds(Math.Max(1, _rabbitOptions.RetryConnectDelaySeconds));

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunConsumerLoopAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (BrokerUnreachableException ex)
            {
                _logger.LogWarning(
                    ex,
                    "[RabbitMQ Worker] Chưa thể kết nối RabbitMQ tại {Host}:{Port}. Thử lại sau {DelaySeconds}s...",
                    _rabbitOptions.HostName, _rabbitOptions.Port, retryDelay.TotalSeconds);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "[RabbitMQ Worker] Phiên tiêu thụ gặp lỗi. Khởi tạo lại sau {DelaySeconds}s...",
                    retryDelay.TotalSeconds);
            }

            await Task.Delay(retryDelay, stoppingToken);
        }

        _logger.LogInformation("[RabbitMQ Worker] Đã dừng dịch vụ xử lý nền.");
    }

    private async Task RunConsumerLoopAsync(CancellationToken stoppingToken)
    {
        var factory = new ConnectionFactory
        {
            HostName = _rabbitOptions.HostName,
            Port = _rabbitOptions.Port,
            UserName = _rabbitOptions.UserName,
            Password = _rabbitOptions.Password,
            VirtualHost = _rabbitOptions.VirtualHost,
            AutomaticRecoveryEnabled = true,
            NetworkRecoveryInterval = TimeSpan.FromSeconds(Math.Max(1, _rabbitOptions.NetworkRecoveryIntervalSeconds))
        };

        await using var connection = await factory.CreateConnectionAsync(stoppingToken);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);

        await channel.QueueDeclareAsync(
            queue: _rabbitOptions.QueueName,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: null,
            cancellationToken: stoppingToken);

        await channel.ExchangeDeclareAsync(
            exchange: _rabbitOptions.EventsExchange,
            type: ExchangeType.Topic,
            durable: true,
            autoDelete: false,
            arguments: null,
            cancellationToken: stoppingToken);

        await channel.BasicQosAsync(
            prefetchSize: 0,
            prefetchCount: Math.Max((ushort)1, _workerOptions.PrefetchCount),
            global: false,
            cancellationToken: stoppingToken);

        var connectionClosedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.ConnectionShutdownAsync += (_, args) =>
        {
            _logger.LogWarning("[RabbitMQ Worker] Kết nối RabbitMQ đã đóng: {ReplyText}", args.ReplyText);
            connectionClosedTcs.TrySetResult();
            return Task.CompletedTask;
        };

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += async (_, eventArgs) =>
        {
            await HandleJobAsync(channel, eventArgs, stoppingToken);
        };

        await channel.BasicConsumeAsync(
            queue: _rabbitOptions.QueueName,
            autoAck: false,
            consumer: consumer,
            cancellationToken: stoppingToken);

        _logger.LogInformation(
            "[RabbitMQ Worker] Đang lắng nghe '{Queue}' và sẽ phát sự kiện tới Exchange '{Exchange}'.",
            _rabbitOptions.QueueName, _rabbitOptions.EventsExchange);

        using var registration = stoppingToken.Register(() => connectionClosedTcs.TrySetResult());
        await connectionClosedTcs.Task;
    }

    private async Task HandleJobAsync(
        IChannel channel,
        BasicDeliverEventArgs eventArgs,
        CancellationToken stoppingToken)
    {
        var deliveryTag = eventArgs.DeliveryTag;
        BookingJobMessage? job;

        try
        {
            var json = Encoding.UTF8.GetString(eventArgs.Body.Span);
            job = JsonSerializer.Deserialize<BookingJobMessage>(json);
        }
        catch (JsonException ex)
        {
            _logger.LogError(ex, "[RabbitMQ Worker] Thông điệp JSON không hợp lệ (DeliveryTag={DeliveryTag}). Loại bỏ.", deliveryTag);
            await channel.BasicNackAsync(deliveryTag, multiple: false, requeue: false, cancellationToken: stoppingToken);
            return;
        }

        if (job is null)
        {
            await channel.BasicNackAsync(deliveryTag, multiple: false, requeue: false, cancellationToken: stoppingToken);
            return;
        }

        var correlationId = string.IsNullOrWhiteSpace(job.CorrelationId)
            ? job.BookingId.ToString("N")[..12]
            : job.CorrelationId;

        using var scope = _logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = correlationId });

        _logger.LogInformation(
            "[RabbitMQ Worker] Nhận job Booking={BookingId}, EventId={EventId}, UserId={UserId}, Quantity={Quantity}, Priority={Priority}, CorrelationId={CorrelationId}",
            job.BookingId, job.EventId, job.UserId, job.Quantity, job.Priority, correlationId);

        try
        {
            // 1. Phát sự kiện BookingProcessing lên Event Bus (Chapter 07)
            await _eventPublisher.PublishLifecycleEventAsync(
                channel,
                MessagingNames.BookingProcessingRoutingKey,
                CreateEvent(job, "BookingProcessing", "Processing", "Worker đã nhận yêu cầu từ RabbitMQ và đang kiểm tra xác nhận vé...", correlationId),
                stoppingToken);

            // 2. Mô phỏng độ trễ xử lý nghiệp vụ phía sau
            var delayMs = Math.Max(0, _workerOptions.ProcessingDelayMs);
            if (delayMs > 0)
            {
                await Task.Delay(delayMs, stoppingToken);
            }

            // 3. Tra cứu tồn kho hiện tại qua HTTP resilient client và gọi gRPC xác thực bước cuối
            var availableTickets = await _apiReadClient.GetAvailableTicketsAsync(job.EventId, correlationId, stoppingToken);
            if (availableTickets is null)
            {
                await PublishOutcomeAndAckAsync(
                    channel,
                    deliveryTag,
                    job,
                    isConfirmed: false,
                    message: $"Không tìm thấy sự kiện mã {job.EventId} để xác nhận.",
                    correlationId,
                    stoppingToken);
                return;
            }

            var grpcHeaders = new Metadata
            {
                { CorrelationIdExtensions.HeaderName.ToLowerInvariant(), correlationId }
            };

            var deadline = DateTime.UtcNow.AddSeconds(Math.Max(1, _workerOptions.GrpcTimeoutSeconds));
            var authReply = await _grpcClient.AuthorizeBookingConfirmationAsync(
                new AuthorizeConfirmationRequest
                {
                    BookingId = job.BookingId.ToString(),
                    EventId = job.EventId,
                    UserId = job.UserId,
                    Quantity = job.Quantity,
                    AvailableTickets = availableTickets.Value
                },
                headers: grpcHeaders,
                deadline: deadline,
                cancellationToken: stoppingToken);

            // 4. Phát sự kiện kết quả (BookingConfirmed / BookingRejected) trước khi BasicAckAsync
            await PublishOutcomeAndAckAsync(
                channel,
                deliveryTag,
                job,
                isConfirmed: authReply.IsAuthorized,
                message: authReply.Message,
                correlationId,
                stoppingToken);
        }
        catch (RpcException ex) when (ex.StatusCode is StatusCode.Unavailable or StatusCode.DeadlineExceeded)
        {
            _logger.LogWarning(
                ex,
                "[RabbitMQ Worker] Dịch vụ gRPC tạm thời lỗi ({StatusCode}) cho Booking={BookingId}. Đưa lại hàng đợi (requeue=true).",
                ex.StatusCode, job.BookingId);
            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
            await channel.BasicNackAsync(deliveryTag, multiple: false, requeue: true, cancellationToken: stoppingToken);
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "[RabbitMQ Worker] Lỗi nghiệp vụ gRPC ({StatusCode}) cho Booking={BookingId}.", ex.StatusCode, job.BookingId);
            await PublishOutcomeAndAckAsync(
                channel,
                deliveryTag,
                job,
                isConfirmed: false,
                message: $"Không thể xác thực qua gRPC ({ex.StatusCode}): {ex.Status.Detail}",
                correlationId,
                stoppingToken);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(
                ex,
                "[RabbitMQ Worker] Không đọc được tồn kho từ TicketBooking.Api cho Booking={BookingId}. Đưa lại hàng đợi (requeue=true).",
                job.BookingId);
            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
            await channel.BasicNackAsync(deliveryTag, multiple: false, requeue: true, cancellationToken: stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            _logger.LogInformation("[RabbitMQ Worker] Đang dừng khi xử lý Booking={BookingId}. Không ACK để RabbitMQ giao lại.", job.BookingId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[RabbitMQ Worker] Lỗi không xác định khi xử lý Booking={BookingId}. Loại bỏ thông điệp.", job.BookingId);
            await channel.BasicNackAsync(deliveryTag, multiple: false, requeue: false, cancellationToken: stoppingToken);
        }
    }

    private async Task PublishOutcomeAndAckAsync(
        IChannel channel,
        ulong deliveryTag,
        BookingJobMessage job,
        bool isConfirmed,
        string message,
        string correlationId,
        CancellationToken stoppingToken)
    {
        var routingKey = isConfirmed
            ? MessagingNames.BookingConfirmedRoutingKey
            : MessagingNames.BookingRejectedRoutingKey;
        var eventType = isConfirmed ? "BookingConfirmed" : "BookingRejected";
        var status = isConfirmed ? "Confirmed" : "Rejected";

        await _eventPublisher.PublishLifecycleEventAsync(
            channel,
            routingKey,
            CreateEvent(job, eventType, status, message, correlationId),
            stoppingToken);

        await channel.BasicAckAsync(deliveryTag, multiple: false, cancellationToken: stoppingToken);
        Interlocked.Increment(ref _processedJobCount);

        _logger.LogInformation(
            "[RabbitMQ Worker] Đã phát {EventType} và BasicAck Booking={BookingId} (CorrelationId={CorrelationId}).",
            eventType, job.BookingId, correlationId);
    }

    private static BookingLifecycleEvent CreateEvent(
        BookingJobMessage job,
        string eventType,
        string status,
        string message,
        string correlationId) =>
        new(
            MessageEventId: Guid.NewGuid(),
            EventType: eventType,
            Version: 1,
            BookingId: job.BookingId,
            TicketEventId: job.EventId,
            EventTitle: job.EventTitle,
            UserId: job.UserId,
            Quantity: job.Quantity,
            TotalPrice: job.TotalPrice,
            Status: status,
            Message: message,
            OccurredAt: DateTimeOffset.UtcNow,
            SourceService: ServiceIdentity,
            CorrelationId: correlationId);
}
