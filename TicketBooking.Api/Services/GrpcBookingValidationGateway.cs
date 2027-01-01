using System.Diagnostics;
using Grpc.Core;
using Microsoft.Extensions.Options;
using TicketBooking.Api.Options;
using TicketBooking.Grpc;
using TicketBooking.Messaging.Observability;

namespace TicketBooking.Api.Services;

public sealed record GrpcCallResult<T>(
    bool IsSuccess,
    T? Value,
    int HttpStatusCode,
    string ErrorCode,
    string ErrorMessage)
{
    public static GrpcCallResult<T> Success(T value) =>
        new(true, value, StatusCodes.Status200OK, string.Empty, string.Empty);

    public static GrpcCallResult<T> Failure(int httpStatusCode, string errorCode, string errorMessage) =>
        new(false, default, httpStatusCode, errorCode, errorMessage);
}

/// <summary>
/// Lớp cổng giao tiếp gRPC nội bộ tới TicketBooking.GrpcService.
/// Áp dụng deadline, CancellationToken, Correlation ID và retry giới hạn (exponential backoff + jitter).
/// </summary>
public sealed class GrpcBookingValidationGateway
{
    private readonly BookingValidationService.BookingValidationServiceClient _client;
    private readonly GrpcClientOptions _options;
    private readonly ILogger<GrpcBookingValidationGateway> _logger;

    public GrpcBookingValidationGateway(
        BookingValidationService.BookingValidationServiceClient client,
        IOptions<GrpcClientOptions> options,
        ILogger<GrpcBookingValidationGateway> logger)
    {
        _client = client;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<GrpcCallResult<ValidateBookingReply>> ValidateAndPriceBookingAsync(
        ValidateBookingRequest request,
        string? correlationId,
        CancellationToken cancellationToken)
    {
        return await ExecuteWithRetryAsync(
            operationName: nameof(BookingValidationService.BookingValidationServiceClient.ValidateAndPriceBookingAsync),
            correlationId: correlationId,
            rpcCall: (headers, deadline) => _client.ValidateAndPriceBookingAsync(
                request,
                headers: headers,
                deadline: deadline,
                cancellationToken: cancellationToken).ResponseAsync,
            cancellationToken: cancellationToken);
    }

    private async Task<GrpcCallResult<T>> ExecuteWithRetryAsync<T>(
        string operationName,
        string? correlationId,
        Func<Metadata, DateTime, Task<T>> rpcCall,
        CancellationToken cancellationToken)
    {
        var timeoutSeconds = Math.Max(1, _options.RequestTimeoutSeconds);
        var maxRetries = Math.Clamp(_options.MaxRetryAttempts, 0, 5);
        var initialBackoffMs = Math.Max(50, _options.InitialBackoffMs);

        var headers = new Metadata();
        if (!string.IsNullOrWhiteSpace(correlationId))
        {
            headers.Add(CorrelationIdExtensions.HeaderName.ToLowerInvariant(), correlationId);
        }

        for (var attempt = 0; attempt <= maxRetries; attempt++)
        {
            var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
            var stopwatch = Stopwatch.StartNew();

            try
            {
                var reply = await rpcCall(headers, deadline);
                stopwatch.Stop();

                _logger.LogInformation(
                    "[gRPC Client] {Operation} thành công sau {ElapsedMs}ms (Attempt={Attempt}, Target={Target})",
                    operationName, stopwatch.ElapsedMilliseconds, attempt + 1, _options.BookingValidationUrl);

                return GrpcCallResult<T>.Success(reply);
            }
            catch (RpcException ex) when (ex.StatusCode == StatusCode.Unavailable && attempt < maxRetries)
            {
                stopwatch.Stop();
                var backoffMs = initialBackoffMs * (1 << attempt) + Random.Shared.Next(0, 100);

                _logger.LogWarning(
                    "[gRPC Client] {Operation} gặp Unavailable ở lần {Attempt}/{MaxAttempts}. Thử lại sau {BackoffMs}ms (exponential backoff + jitter)...",
                    operationName, attempt + 1, maxRetries + 1, backoffMs);

                await Task.Delay(TimeSpan.FromMilliseconds(backoffMs), cancellationToken);
            }
            catch (RpcException ex)
            {
                stopwatch.Stop();
                _logger.LogWarning(
                    ex,
                    "[gRPC Client] {Operation} thất bại sau {ElapsedMs}ms: StatusCode={StatusCode}, Detail={Detail}",
                    operationName, stopwatch.ElapsedMilliseconds, ex.StatusCode, ex.Status.Detail);

                return MapRpcException<T>(ex, timeoutSeconds);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                stopwatch.Stop();
                _logger.LogInformation("[gRPC Client] {Operation} bị hủy theo CancellationToken.", operationName);
                return GrpcCallResult<T>.Failure(499, "REQUEST_CANCELLED", "Yêu cầu đã bị hủy.");
            }
        }

        return GrpcCallResult<T>.Failure(
            StatusCodes.Status503ServiceUnavailable,
            "GRPC_SERVICE_UNAVAILABLE",
            "Dịch vụ xác thực gRPC nội bộ tạm thời không khả dụng sau khi thử lại.");
    }

    private static GrpcCallResult<T> MapRpcException<T>(RpcException ex, int timeoutSeconds) =>
        ex.StatusCode switch
        {
            StatusCode.InvalidArgument => GrpcCallResult<T>.Failure(
                StatusCodes.Status400BadRequest,
                "GRPC_INVALID_ARGUMENT",
                ex.Status.Detail),
            StatusCode.DeadlineExceeded => GrpcCallResult<T>.Failure(
                StatusCodes.Status504GatewayTimeout,
                "GRPC_DEADLINE_EXCEEDED",
                $"Dịch vụ xác thực gRPC vượt quá thời gian chờ ({timeoutSeconds}s)."),
            StatusCode.Cancelled => GrpcCallResult<T>.Failure(
                499,
                "GRPC_REQUEST_CANCELLED",
                "Yêu cầu đã bị hủy bởi máy khách."),
            StatusCode.Unavailable => GrpcCallResult<T>.Failure(
                StatusCodes.Status503ServiceUnavailable,
                "GRPC_SERVICE_UNAVAILABLE",
                "Dịch vụ xác thực gRPC nội bộ tạm thời không khả dụng. Vui lòng thử lại sau."),
            _ => GrpcCallResult<T>.Failure(
                StatusCodes.Status502BadGateway,
                "GRPC_CALL_FAILED",
                $"Lỗi giao tiếp dịch vụ nội bộ ({ex.StatusCode}): {ex.Status.Detail}")
        };
}
