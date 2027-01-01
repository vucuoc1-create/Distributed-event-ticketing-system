namespace TicketBooking.Contracts.Messaging;

/// <summary>
/// Thông điệp công việc xác nhận đặt vé được gửi qua hàng đợi RabbitMQ (Chapter 06 - 08).
/// </summary>
public sealed record BookingJobMessage(
    Guid BookingId,
    int EventId,
    string EventTitle,
    string UserId,
    int Quantity,
    int AvailableTicketsSnapshot,
    decimal TotalPrice,
    string ValidationReference,
    int Priority,
    DateTimeOffset CreatedAt,
    string CorrelationId = ""
);
