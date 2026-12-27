using System.Collections.Concurrent;
using TicketBooking.Contracts.Notifications;

namespace TicketBooking.NotificationApi.Services;

/// <summary>
/// Kho lưu trữ tạm lịch sử thông báo đã nhận từ Event Bus theo từng mã đơn đặt vé.
/// </summary>
public sealed class NotificationStore
{
    private readonly ConcurrentDictionary<Guid, List<BookingNotificationDto>> _notificationsByBooking = new();
    private readonly object _listLock = new();

    public void Add(BookingNotificationDto notification)
    {
        var list = _notificationsByBooking.GetOrAdd(notification.BookingId, _ => []);
        lock (_listLock)
        {
            list.Add(notification);
        }
    }

    public IReadOnlyList<BookingNotificationDto>? GetByBookingId(Guid bookingId)
    {
        if (!_notificationsByBooking.TryGetValue(bookingId, out var list))
        {
            return null;
        }

        lock (_listLock)
        {
            return list.ToList();
        }
    }
}
