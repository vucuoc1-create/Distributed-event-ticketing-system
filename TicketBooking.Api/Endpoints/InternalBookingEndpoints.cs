using Microsoft.AspNetCore.SignalR;
using TicketBooking.Api.Hubs;
using TicketBooking.Api.Models;
using TicketBooking.Api.Services;
using TicketBooking.Contracts.Internal;

namespace TicketBooking.Api.Endpoints;

/// <summary>
/// Các endpoint nội bộ để TicketBooking.Worker đồng bộ trạng thái và tồn kho
/// về kho dữ liệu trung tâm và đẩy thông báo SignalR thời gian thực cho Client.
/// </summary>
public static class InternalBookingEndpoints
{
    public static void MapInternalBookingEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/internal/bookings");

        group.MapGet("/{id:guid}/context", (Guid id, InMemoryBookingStore store) =>
        {
            var booking = store.GetBooking(id);
            if (booking is null)
            {
                return Results.NotFound(new ApiError("BOOKING_NOT_FOUND", $"Không tìm thấy đơn {id}."));
            }

            var ev = store.GetEvent(booking.EventId);
            var context = new BookingProcessingContextResponse(
                BookingId: booking.Id,
                EventId: booking.EventId,
                EventTitle: booking.EventTitle,
                UserId: booking.UserId,
                Quantity: booking.Quantity,
                CurrentAvailableTickets: ev?.AvailableTickets ?? 0,
                CurrentStatus: booking.Status
            );

            return Results.Ok(context);
        });

        group.MapPost("/{id:guid}/processing", async (
            Guid id,
            UpdateBookingProcessingRequest request,
            InMemoryBookingStore store,
            IHubContext<TicketHub> hubContext,
            ILoggerFactory loggerFactory,
            CancellationToken cancellationToken) =>
        {
            var updated = store.UpdateBookingStatus(id, "Processing", DateTimeOffset.UtcNow);
            if (updated is null)
            {
                return Results.NotFound(new ApiError("BOOKING_NOT_FOUND", $"Không tìm thấy đơn {id}."));
            }

            var logger = loggerFactory.CreateLogger("InternalBookingEndpoints");
            await PublishSignalRUpdateAsync(updated, request.Message, hubContext, logger, cancellationToken);
            return Results.Ok(updated);
        });

        group.MapPost("/{id:guid}/complete", async (
            Guid id,
            CompleteBookingRequest request,
            InMemoryBookingStore store,
            IHubContext<TicketHub> hubContext,
            ILoggerFactory loggerFactory,
            CancellationToken cancellationToken) =>
        {
            var logger = loggerFactory.CreateLogger("InternalBookingEndpoints");
            var existing = store.GetBooking(id);
            if (existing is null)
            {
                return Results.NotFound(new ApiError("BOOKING_NOT_FOUND", $"Không tìm thấy đơn {id}."));
            }

            // Đảm bảo idempotency cơ bản khi Worker gửi lại do at-least-once delivery
            if (existing.Status is "Confirmed" or "Rejected")
            {
                logger.LogInformation(
                    "Bỏ qua cập nhật trùng lặp cho Booking={BookingId} vì đã ở trạng thái cuối {Status}.",
                    id, existing.Status);
                return Results.Ok(existing);
            }

            string finalStatus = "Rejected";
            string finalMessage = request.Message;

            if (request.IsConfirmed)
            {
                if (store.TryConfirmAndDeductTickets(id, out var confirmedEvent, out var confirmedBooking)
                    && confirmedEvent is not null
                    && confirmedBooking is not null)
                {
                    finalStatus = "Confirmed";
                    finalMessage = $"Đặt vé thành công! Đã xác nhận {confirmedBooking.Quantity} vé cho '{confirmedEvent.Title}'. {request.Message}";
                }
                else
                {
                    finalStatus = "Rejected";
                    finalMessage = "Đặt vé không thành công do số vé còn lại vừa thay đổi trong lúc xác nhận.";
                }
            }

            var updated = store.UpdateBookingStatus(id, finalStatus, DateTimeOffset.UtcNow);
            if (updated is null)
            {
                return Results.NotFound(new ApiError("BOOKING_NOT_FOUND", $"Không tìm thấy đơn {id}."));
            }

            await PublishSignalRUpdateAsync(updated, finalMessage, hubContext, logger, cancellationToken);
            return Results.Ok(updated);
        });
    }

    private static async Task PublishSignalRUpdateAsync(
        BookingDto booking,
        string message,
        IHubContext<TicketHub> hubContext,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        logger.LogInformation(
            "Cập nhật trạng thái Booking {BookingId}: Status={Status}, Message={Message}",
            booking.Id, booking.Status, message);

        var statusMessage = new BookingStatusMessage(
            BookingId: booking.Id,
            Status: booking.Status,
            Message: message,
            UpdatedAt: booking.UpdatedAt
        );

        var groupName = BookingGroups.ForBooking(booking.Id);
        await hubContext.Clients.Group(groupName).SendAsync("BookingStatusChanged", statusMessage, cancellationToken);
    }
}
