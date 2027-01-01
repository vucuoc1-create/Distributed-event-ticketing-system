namespace TicketBooking.Contracts.Messaging;

/// <summary>
/// Sự kiện vòng đời đơn đặt vé phát lên Topic Exchange cho các dịch vụ subscriber độc lập (Chapter 07 - 08).
/// Hỗ trợ kiểm tra trùng lặp qua MessageEventId, phiên bản Version và truy vết CorrelationId.
/// </summary>
public sealed record BookingLifecycleEvent(
    Guid MessageEventId,
    string EventType,
    int Version,
    Guid BookingId,
    int TicketEventId,
    string EventTitle,
    string UserId,
    int Quantity,
    decimal TotalPrice,
    string Status,
    string Message,
    DateTimeOffset OccurredAt,
    string SourceService,
    string CorrelationId = ""
);
