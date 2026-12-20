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
using TicketBooking.Worker.Options;

namespace TicketBooking.Worker.Services;

/// <summary>
/// Dịch vụ xử lý nền lắng nghe hàng đợi RabbitMQ với manual ACK (autoAck: false),
/// gọi xác thực nội bộ qua gRPC và đồng bộ trạng thái về TicketBooking.Api.
/// </summary>
public sealed class BookingQueueConsumerWorker : BackgroundService
{
    private readonly RabbitMqWorkerOptions _rabbitOptions;
    private readonly WorkerServiceOptions _workerOptions;
    private readonly BookingApiSyncClient _apiSyncClient;
    private readonly BookingValidationService.BookingValidationServiceClient _grpcClient;
    private readonly ILogger<BookingQueueConsumerWorker> _logger;

    public BookingQueueConsumerWorker(
        IOptions<RabbitMqWorkerOptions> rabbitOptions,
        IOptions<WorkerServiceOptions> workerOptions,
        BookingApiSyncClient apiSyncClient,
        BookingValidationService.BookingValidationServiceClient grpcClient,
        ILogger<BookingQueueConsumerWorker> logger)
    {
        _rabbitOptions = rabbitOptions.Value;
        _workerOptions = workerOptions.Value;
        _apiSyncClient = apiSyncClient;
        _grpcClient = grpcClient;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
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

        // Phân phối công việc công bằng khi chạy nhiều Worker cạnh tranh (Competing Consumers)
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
            await HandleMessageAsync(channel, eventArgs, stoppingToken);
        };

        await channel.BasicConsumeAsync(
            queue: _rabbitOptions.QueueName,
            autoAck: false,
            consumer: consumer,
            cancellationToken: stoppingToken);

        _logger.LogInformation(
            "[RabbitMQ Worker] Đang lắng nghe hàng đợi '{Queue}' tại {Host}:{Port} (autoAck=false, prefetch={Prefetch})...",
            _rabbitOptions.QueueName, _rabbitOptions.HostName, _rabbitOptions.Port, _workerOptions.PrefetchCount);

        using var registration = stoppingToken.Register(() => connectionClosedTcs.TrySetResult());
        await connectionClosedTcs.Task;
    }

    private async Task HandleMessageAsync(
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
            _logger.LogError(ex, "[RabbitMQ Worker] Thông điệp JSON không hợp lệ (DeliveryTag={DeliveryTag}). Loại bỏ khỏi hàng đợi.", deliveryTag);
            await channel.BasicNackAsync(deliveryTag, multiple: false, requeue: false, cancellationToken: stoppingToken);
            return;
        }

        if (job is null)
        {
            _logger.LogWarning("[RabbitMQ Worker] Thông điệp giải mã ra null (DeliveryTag={DeliveryTag}). Loại bỏ khỏi hàng đợi.", deliveryTag);
            await channel.BasicNackAsync(deliveryTag, multiple: false, requeue: false, cancellationToken: stoppingToken);
            return;
        }

        _logger.LogInformation(
            "[RabbitMQ Worker] Nhận công việc Booking={BookingId}, EventId={EventId}, UserId={UserId}, Quantity={Quantity}, Priority={Priority}, DeliveryTag={DeliveryTag}",
            job.BookingId, job.EventId, job.UserId, job.Quantity, job.Priority, deliveryTag);

        try
        {
            // 1. Báo sang API chuyển sang trạng thái Processing (đồng thời đẩy SignalR cho Client)
            var found = await _apiSyncClient.MarkProcessingAsync(
                job.BookingId,
                "Worker đã nhận yêu cầu từ RabbitMQ và đang kiểm tra xác nhận vé...",
                stoppingToken);

            if (!found)
            {
                _logger.LogWarning(
                    "[RabbitMQ Worker] Không tìm thấy Booking={BookingId} trên API (có thể API vừa khởi động lại). Xác nhận bỏ qua.",
                    job.BookingId);
                await channel.BasicAckAsync(deliveryTag, multiple: false, cancellationToken: stoppingToken);
                return;
            }

            // 2. Mô phỏng độ trễ kiểm tra nghiệp vụ phía sau
            var delayMs = Math.Max(0, _workerOptions.ProcessingDelayMs);
            if (delayMs > 0)
            {
                await Task.Delay(delayMs, stoppingToken);
            }

            // 3. Lấy tồn kho mới nhất trước khi xác thực gRPC
            var context = await _apiSyncClient.GetProcessingContextAsync(job.BookingId, stoppingToken);
            if (context is null)
            {
                await channel.BasicAckAsync(deliveryTag, multiple: false, cancellationToken: stoppingToken);
                return;
            }

            // 4. Gọi dịch vụ nội bộ gRPC xác thực bước cuối (Chapter 05 + Chapter 06)
            var deadline = DateTime.UtcNow.AddSeconds(Math.Max(1, _workerOptions.GrpcTimeoutSeconds));
            var authReply = await _grpcClient.AuthorizeBookingConfirmationAsync(
                new AuthorizeConfirmationRequest
                {
                    BookingId = context.BookingId.ToString(),
                    EventId = context.EventId,
                    UserId = context.UserId,
                    Quantity = context.Quantity,
                    AvailableTickets = context.CurrentAvailableTickets
                },
                deadline: deadline,
                cancellationToken: stoppingToken);

            // 5. Đồng bộ kết quả cuối cùng về API (trừ vé nếu Confirmed và đẩy SignalR)
            await _apiSyncClient.CompleteBookingAsync(
                job.BookingId,
                authReply.IsAuthorized,
                authReply.Message,
                stoppingToken);

            // 6. Xác nhận ACK thủ công để RabbitMQ xóa thông điệp khỏi hàng đợi
            await channel.BasicAckAsync(deliveryTag, multiple: false, cancellationToken: stoppingToken);

            _logger.LogInformation(
                "[RabbitMQ Worker] Hoàn tất xử lý & BasicAck Booking={BookingId} (Authorized={Authorized}, Reason={Reason}).",
                job.BookingId, authReply.IsAuthorized, authReply.ReasonCode);
        }
        catch (RpcException ex) when (ex.StatusCode is StatusCode.Unavailable or StatusCode.DeadlineExceeded)
        {
            _logger.LogWarning(
                ex,
                "[RabbitMQ Worker] Dịch vụ gRPC tạm thời lỗi ({StatusCode}) khi xử lý Booking={BookingId}. Đưa thông điệp trở lại hàng đợi (requeue=true).",
                ex.StatusCode, job.BookingId);
            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
            await channel.BasicNackAsync(deliveryTag, multiple: false, requeue: true, cancellationToken: stoppingToken);
        }
        catch (RpcException ex)
        {
            _logger.LogError(
                ex,
                "[RabbitMQ Worker] Lỗi nghiệp vụ gRPC ({StatusCode}) cho Booking={BookingId}. Từ chối đơn và ACK.",
                ex.StatusCode, job.BookingId);
            await _apiSyncClient.CompleteBookingAsync(
                job.BookingId,
                isConfirmed: false,
                $"Không thể xác thực qua gRPC ({ex.StatusCode}): {ex.Status.Detail}",
                stoppingToken);
            await channel.BasicAckAsync(deliveryTag, multiple: false, cancellationToken: stoppingToken);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(
                ex,
                "[RabbitMQ Worker] Tạm thời không liên lạc được với TicketBooking.Api khi xử lý Booking={BookingId}. Đưa lại hàng đợi (requeue=true).",
                job.BookingId);
            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
            await channel.BasicNackAsync(deliveryTag, multiple: false, requeue: true, cancellationToken: stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            _logger.LogInformation(
                "[RabbitMQ Worker] Worker đang dừng khi xử lý dở Booking={BookingId}. Không gửi ACK để RabbitMQ giao lại.",
                job.BookingId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[RabbitMQ Worker] Lỗi không xác định khi xử lý Booking={BookingId}. Loại bỏ thông điệp.", job.BookingId);
            await channel.BasicNackAsync(deliveryTag, multiple: false, requeue: false, cancellationToken: stoppingToken);
        }
    }
}
