using System.Diagnostics;
using Grpc.Core;
using Microsoft.Extensions.Options;
using TicketBooking.Api.Options;
using TicketBooking.Grpc;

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
/// Đóng gói chính sách deadline, truyền CancellationToken và chuẩn hóa ánh xạ RpcException.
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
        CancellationToken cancellationToken)
    {
        return await ExecuteRpcAsync(
            operationName: nameof(BookingValidationService.BookingValidationServiceClient.ValidateAndPriceBookingAsync),
            rpcCall: deadline => _client.ValidateAndPriceBookingAsync(
                request,
                deadline: deadline,
                cancellationToken: cancellationToken).ResponseAsync,
            cancellationToken: cancellationToken);
    }

    public async Task<GrpcCallResult<AuthorizeConfirmationReply>> AuthorizeBookingConfirmationAsync(
        AuthorizeConfirmationRequest request,
        CancellationToken cancellationToken)
    {
        return await ExecuteRpcAsync(
            operationName: nameof(BookingValidationService.BookingValidationServiceClient.AuthorizeBookingConfirmationAsync),
            rpcCall: deadline => _client.AuthorizeBookingConfirmationAsync(
                request,
                deadline: deadline,
                cancellationToken: cancellationToken).ResponseAsync,
            cancellationToken: cancellationToken);
    }

    private async Task<GrpcCallResult<T>> ExecuteRpcAsync<T>(
        string operationName,
        Func<DateTime, Task<T>> rpcCall,
        CancellationToken cancellationToken)
    {
        var timeoutSeconds = Math.Max(1, _options.RequestTimeoutSeconds);
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        var stopwatch = Stopwatch.StartNew();

        try
        {
            var reply = await rpcCall(deadline);
            stopwatch.Stop();

            _logger.LogInformation(
                "[gRPC Client] {Operation} hoàn tất trong {ElapsedMs}ms (Target={Target})",
                operationName, stopwatch.ElapsedMilliseconds, _options.BookingValidationUrl);

            return GrpcCallResult<T>.Success(reply);
        }
        catch (RpcException ex)
        {
            stopwatch.Stop();
            _logger.LogWarning(
                ex,
                "[gRPC Client] {Operation} thất bại sau {ElapsedMs}ms: StatusCode={StatusCode}, Detail={Detail}",
                operationName, stopwatch.ElapsedMilliseconds, ex.StatusCode, ex.Status.Detail);

            return ex.StatusCode switch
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
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            stopwatch.Stop();
            _logger.LogInformation("[gRPC Client] {Operation} bị hủy theo CancellationToken.", operationName);
            return GrpcCallResult<T>.Failure(499, "REQUEST_CANCELLED", "Yêu cầu đã bị hủy.");
        }
    }
}
