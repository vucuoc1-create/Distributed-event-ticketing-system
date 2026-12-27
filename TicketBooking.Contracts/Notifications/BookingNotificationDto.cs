namespace TicketBooking.Contracts.Notifications;

/// <summary>
/// Thông báo kết quả xử lý đơn đặt vé lưu trữ tại NotificationApi và đẩy qua SignalR.
/// </summary>
public sealed record BookingNotificationDto(
    Guid BookingId,
    int TicketEventId,
    string EventTitle,
    string UserId,
    int Quantity,
    decimal TotalPrice,
    string Status,
    string Message,
    DateTimeOffset UpdatedAt
);
