using Microsoft.AspNetCore.SignalR;
using TicketBooking.Api.Hubs;
using TicketBooking.Api.Models;
using TicketBooking.Grpc;

namespace TicketBooking.Api.Services;

/// <summary>
/// Điều phối luồng xử lý bất đồng bộ đơn đặt vé:
/// Pending -> Processing -> gọi gRPC AuthorizeBookingConfirmation -> Confirmed / Rejected -> đẩy SignalR.
/// </summary>
public sealed class BookingProcessingService
{
    private readonly InMemoryBookingStore _store;
    private readonly GrpcBookingValidationGateway _grpcGateway;
    private readonly IHubContext<TicketHub> _hubContext;
    private readonly ILogger<BookingProcessingService> _logger;
    private readonly CancellationToken _stoppingToken;

    public BookingProcessingService(
        InMemoryBookingStore store,
        GrpcBookingValidationGateway grpcGateway,
        IHubContext<TicketHub> hubContext,
        ILogger<BookingProcessingService> logger,
        IHostApplicationLifetime lifetime)
    {
        _store = store;
        _grpcGateway = grpcGateway;
        _hubContext = hubContext;
        _logger = logger;
        _stoppingToken = lifetime.ApplicationStopping;
    }

    public void EnqueueProcessing(Guid bookingId)
    {
        _ = ProcessBookingAsync(bookingId);
    }

    private async Task ProcessBookingAsync(Guid bookingId)
    {
        try
        {
            // Bước 1: Mô phỏng đưa vào hàng đợi và chuyển sang trạng thái Processing
            await Task.Delay(TimeSpan.FromSeconds(1.5), _stoppingToken);
            await UpdateAndNotifyAsync(
                bookingId,
                newStatus: "Processing",
                message: "Hệ thống đang kiểm tra tồn kho và xác thực đơn qua dịch vụ gRPC nội bộ...");

            // Bước 2: Mô phỏng độ trễ xử lý nghiệp vụ trước khi xác thực gRPC
            await Task.Delay(TimeSpan.FromSeconds(2.0), _stoppingToken);

            var currentBooking = _store.GetBooking(bookingId);
            if (currentBooking is null)
            {
                return;
            }

            var currentEvent = _store.GetEvent(currentBooking.EventId);
            var availableTickets = currentEvent?.AvailableTickets ?? 0;

            var authResult = await _grpcGateway.AuthorizeBookingConfirmationAsync(
                new AuthorizeConfirmationRequest
                {
                    BookingId = currentBooking.Id.ToString(),
                    EventId = currentBooking.EventId,
                    UserId = currentBooking.UserId,
                    Quantity = currentBooking.Quantity,
                    AvailableTickets = availableTickets
                },
                _stoppingToken);

            if (!authResult.IsSuccess || authResult.Value is null)
            {
                await UpdateAndNotifyAsync(
                    bookingId,
                    newStatus: "Rejected",
                    message: $"Không thể xác thực đơn qua gRPC: {authResult.ErrorMessage}");
                return;
            }

            var authReply = authResult.Value;
            if (!authReply.IsAuthorized)
            {
                await UpdateAndNotifyAsync(
                    bookingId,
                    newStatus: "Rejected",
                    message: authReply.Message);
                return;
            }

            if (_store.TryConfirmAndDeductTickets(bookingId, out var confirmedEvent, out var confirmedBooking)
                && confirmedEvent is not null
                && confirmedBooking is not null)
            {
                await UpdateAndNotifyAsync(
                    bookingId,
                    newStatus: "Confirmed",
                    message: $"Đặt vé thành công! Đã xác nhận {confirmedBooking.Quantity} vé cho '{confirmedEvent.Title}'. {authReply.Message}");
            }
            else
            {
                await UpdateAndNotifyAsync(
                    bookingId,
                    newStatus: "Rejected",
                    message: "Đặt vé không thành công do số vé còn lại vừa thay đổi trong lúc xác nhận.");
            }
        }
        catch (OperationCanceledException) when (_stoppingToken.IsCancellationRequested)
        {
            _logger.LogInformation("Hủy xử lý nền Booking={BookingId} do ứng dụng đang tắt.", bookingId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi không mong muốn khi xử lý nền Booking={BookingId}", bookingId);
            await UpdateAndNotifyAsync(
                bookingId,
                newStatus: "Rejected",
                message: "Xảy ra lỗi nội bộ trong quá trình xác nhận đơn đặt vé.");
        }
    }

    private async Task UpdateAndNotifyAsync(Guid bookingId, string newStatus, string message)
    {
        var updatedBooking = _store.UpdateBookingStatus(bookingId, newStatus, DateTimeOffset.UtcNow);
        if (updatedBooking is null)
        {
            return;
        }

        _logger.LogInformation(
            "Cập nhật trạng thái Booking {BookingId}: Status={Status}, Message={Message}",
            bookingId, newStatus, message);

        var statusMessage = new BookingStatusMessage(
            BookingId: updatedBooking.Id,
            Status: updatedBooking.Status,
            Message: message,
            UpdatedAt: updatedBooking.UpdatedAt
        );

        var groupName = BookingGroups.ForBooking(bookingId);
        await _hubContext.Clients.Group(groupName).SendAsync("BookingStatusChanged", statusMessage, _stoppingToken);
    }
}
