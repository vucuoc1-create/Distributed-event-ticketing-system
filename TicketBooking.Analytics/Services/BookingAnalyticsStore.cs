using TicketBooking.Contracts.Messaging;

namespace TicketBooking.Analytics.Services;

public sealed record AnalyticsSummaryDto(
    int TotalEventsReceived,
    int BookingCreatedCount,
    int BookingProcessingCount,
    int BookingConfirmedCount,
    int BookingRejectedCount,
    int ConfirmedTicketsTotal,
    decimal ConfirmedRevenueTotal,
    DateTimeOffset? LastEventAt
);

/// <summary>
/// Kho thống kê và nhật ký kiểm toán sự kiện theo thời gian thực (Chapter 07 - Bài tập 1).
/// </summary>
public sealed class BookingAnalyticsStore
{
    private readonly object _lock = new();
    private readonly List<BookingLifecycleEvent> _recentEvents = [];

    private int _totalEvents;
    private int _createdCount;
    private int _processingCount;
    private int _confirmedCount;
    private int _rejectedCount;
    private int _confirmedTicketsTotal;
    private decimal _confirmedRevenueTotal;
    private DateTimeOffset? _lastEventAt;

    public void Record(BookingLifecycleEvent evt)
    {
        lock (_lock)
        {
            _totalEvents++;
            _lastEventAt = evt.OccurredAt;

            switch (evt.EventType)
            {
                case "BookingCreated":
                    _createdCount++;
                    break;
                case "BookingProcessing":
                    _processingCount++;
                    break;
                case "BookingConfirmed":
                    _confirmedCount++;
                    _confirmedTicketsTotal += evt.Quantity;
                    _confirmedRevenueTotal += evt.TotalPrice;
                    break;
                case "BookingRejected":
                    _rejectedCount++;
                    break;
            }

            _recentEvents.Insert(0, evt);
            if (_recentEvents.Count > 50)
            {
                _recentEvents.RemoveAt(_recentEvents.Count - 1);
            }
        }
    }

    public AnalyticsSummaryDto GetSummary()
    {
        lock (_lock)
        {
            return new AnalyticsSummaryDto(
                _totalEvents,
                _createdCount,
                _processingCount,
                _confirmedCount,
                _rejectedCount,
                _confirmedTicketsTotal,
                _confirmedRevenueTotal,
                _lastEventAt);
        }
    }

    public IReadOnlyList<BookingLifecycleEvent> GetRecentEvents()
    {
        lock (_lock)
        {
            return _recentEvents.ToList();
        }
    }
}
