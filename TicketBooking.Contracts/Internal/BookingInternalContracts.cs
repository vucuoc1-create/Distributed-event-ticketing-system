namespace TicketBooking.Contracts.Internal;

/// <summary>
/// Ngữ cảnh hiện tại của đơn đặt vé và tồn kho sự kiện phục vụ Worker xử lý.
/// </summary>
public sealed record BookingProcessingContextResponse(
    Guid BookingId,
    int EventId,
    string EventTitle,
    string UserId,
    int Quantity,
    int CurrentAvailableTickets,
    string CurrentStatus
);

/// <summary>
/// Yêu cầu cập nhật trạng thái Processing từ Worker về API trung tâm.
/// </summary>
public sealed record UpdateBookingProcessingRequest(
    string Message
);

/// <summary>
/// Yêu cầu chốt kết quả Confirmed/Rejected từ Worker về API trung tâm.
/// </summary>
public sealed record CompleteBookingRequest(
    bool IsConfirmed,
    string Message
);
