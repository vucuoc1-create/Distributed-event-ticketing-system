using TicketBooking.Api.Models;

namespace TicketBooking.Api.Services;

public enum IdempotencyCheckStatus
{
    NewRequest,
    Replayed,
    Conflict
}

public sealed record IdempotencyCheckResult(
    IdempotencyCheckStatus Status,
    BookingDto? ExistingBooking
);

/// <summary>
/// Kho dữ liệu trong bộ nhớ đảm bảo an toàn đa luồng cho sự kiện, đơn đặt vé và khóa Idempotency-Key.
/// </summary>
public sealed class InMemoryBookingStore
{
    private readonly object _stateLock = new();

    private readonly List<EventDto> _events =
    [
        new(
            Id: 1,
            Title: "Nhạc hội Mùa Xuân 2026",
            Description: "Đêm nhạc giao lưu sinh viên và nghệ sĩ trẻ",
            Location: "Trung tâm Hội nghị Quốc gia, Hà Nội",
            EventDate: DateTimeOffset.UtcNow.AddDays(15),
            TotalTickets: 500,
            AvailableTickets: 120,
            TicketPrice: 250000m
        ),
        new(
            Id: 2,
            Title: "Hội thảo Công nghệ Ứng dụng Phân tán & Cloud",
            Description: "Chuyên đề kiến trúc Microservices, SignalR, GraphQL, gRPC, RabbitMQ và .NET 10",
            Location: "Hội trường A - Đại học Quốc Gia, TP. Hồ Chí Minh",
            EventDate: DateTimeOffset.UtcNow.AddDays(30),
            TotalTickets: 200,
            AvailableTickets: 45,
            TicketPrice: 150000m
        ),
        new(
            Id: 3,
            Title: "Giải đấu Thể thao Điện tử Sinh viên",
            Description: "Chung kết toàn quốc các đội tuyển đại học",
            Location: "Nhà thi đấu Quân khu 7, TP. Hồ Chí Minh",
            EventDate: DateTimeOffset.UtcNow.AddDays(7),
            TotalTickets: 300,
            AvailableTickets: 0,
            TicketPrice: 80000m
        )
    ];

    private readonly List<BookingDto> _bookings = [];
    private readonly Dictionary<string, IdempotencyEntry> _idempotencyEntries = new(StringComparer.Ordinal);

    private sealed record IdempotencyEntry(
        Guid BookingId,
        int EventId,
        string UserId,
        int Quantity
    );

    public IReadOnlyList<EventDto> GetEvents()
    {
        lock (_stateLock)
        {
            return _events.ToList();
        }
    }

    public EventDto? GetEvent(int id)
    {
        lock (_stateLock)
        {
            return _events.FirstOrDefault(e => e.Id == id);
        }
    }

    public BookingDto? GetBooking(Guid id)
    {
        lock (_stateLock)
        {
            return _bookings.FirstOrDefault(b => b.Id == id);
        }
    }

    public IReadOnlyList<BookingDto> GetUserBookings(string userId)
    {
        lock (_stateLock)
        {
            return _bookings
                .Where(b => string.Equals(b.UserId, userId, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
    }

    public (IReadOnlyList<EventDto> Events, IReadOnlyList<BookingDto> Bookings) GetSnapshot()
    {
        lock (_stateLock)
        {
            return (_events.ToList(), _bookings.ToList());
        }
    }

    public IdempotencyCheckResult CheckIdempotency(
        string? idempotencyKey,
        int eventId,
        string userId,
        int quantity)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
        {
            return new IdempotencyCheckResult(IdempotencyCheckStatus.NewRequest, null);
        }

        lock (_stateLock)
        {
            if (!_idempotencyEntries.TryGetValue(idempotencyKey, out var entry))
            {
                return new IdempotencyCheckResult(IdempotencyCheckStatus.NewRequest, null);
            }

            if (entry.EventId != eventId
                || !string.Equals(entry.UserId, userId, StringComparison.OrdinalIgnoreCase)
                || entry.Quantity != quantity)
            {
                return new IdempotencyCheckResult(IdempotencyCheckStatus.Conflict, null);
            }

            var existing = _bookings.FirstOrDefault(b => b.Id == entry.BookingId);
            return existing is null
                ? new IdempotencyCheckResult(IdempotencyCheckStatus.NewRequest, null)
                : new IdempotencyCheckResult(IdempotencyCheckStatus.Replayed, existing);
        }
    }

    public (bool Added, BookingDto StoredBooking) AddBookingIdempotent(
        BookingDto booking,
        string? idempotencyKey)
    {
        lock (_stateLock)
        {
            if (!string.IsNullOrWhiteSpace(idempotencyKey)
                && _idempotencyEntries.TryGetValue(idempotencyKey, out var entry))
            {
                var existing = _bookings.FirstOrDefault(b => b.Id == entry.BookingId);
                if (existing is not null)
                {
                    return (false, existing);
                }
            }

            _bookings.Add(booking);
            if (!string.IsNullOrWhiteSpace(idempotencyKey))
            {
                _idempotencyEntries[idempotencyKey] = new IdempotencyEntry(
                    booking.Id,
                    booking.EventId,
                    booking.UserId,
                    booking.Quantity);
            }

            return (true, booking);
        }
    }

    public bool RemoveBooking(Guid bookingId, string? idempotencyKey = null)
    {
        lock (_stateLock)
        {
            if (!string.IsNullOrWhiteSpace(idempotencyKey)
                && _idempotencyEntries.TryGetValue(idempotencyKey, out var entry)
                && entry.BookingId == bookingId)
            {
                _idempotencyEntries.Remove(idempotencyKey);
            }

            var index = _bookings.FindIndex(b => b.Id == bookingId);
            if (index < 0)
            {
                return false;
            }

            _bookings.RemoveAt(index);
            return true;
        }
    }

    public BookingDto? UpdateBookingStatus(Guid bookingId, string newStatus, DateTimeOffset updatedAt)
    {
        lock (_stateLock)
        {
            var index = _bookings.FindIndex(b => b.Id == bookingId);
            if (index < 0)
            {
                return null;
            }

            var updated = _bookings[index] with
            {
                Status = newStatus,
                UpdatedAt = updatedAt
            };
            _bookings[index] = updated;
            return updated;
        }
    }

    public bool TryConfirmAndDeductTickets(
        Guid bookingId,
        out EventDto? eventInfo,
        out BookingDto? bookingInfo)
    {
        lock (_stateLock)
        {
            eventInfo = null;
            var bookingIndex = _bookings.FindIndex(b => b.Id == bookingId);
            if (bookingIndex < 0)
            {
                bookingInfo = null;
                return false;
            }

            var booking = _bookings[bookingIndex];
            bookingInfo = booking;
            var eventIndex = _events.FindIndex(e => e.Id == booking.EventId);
            if (eventIndex < 0)
            {
                return false;
            }

            var targetEvent = _events[eventIndex];
            if (targetEvent.AvailableTickets < booking.Quantity)
            {
                eventInfo = targetEvent;
                return false;
            }

            eventInfo = targetEvent with
            {
                AvailableTickets = targetEvent.AvailableTickets - booking.Quantity
            };
            _events[eventIndex] = eventInfo;
            return true;
        }
    }
}
