using Microsoft.Extensions.Options;
using TicketBooking.Contracts.Messaging;
using TicketBooking.Messaging.Options;
using TicketBooking.Messaging.RabbitMq;

namespace TicketBooking.Analytics.Services;

/// <summary>
/// Subscriber độc lập đăng ký pattern 'booking.*' để thống kê và ghi nhận toàn bộ sự kiện đặt vé.
/// </summary>
public sealed class BookingAnalyticsSubscriber : RabbitMqTopicSubscriberBase
{
    private static readonly string[] RoutingKeys = [MessagingNames.AllBookingEventsPattern];

    private readonly BookingAnalyticsStore _store;
    private readonly ILogger<BookingAnalyticsSubscriber> _logger;

    public BookingAnalyticsSubscriber(
        IOptions<RabbitMqOptions> options,
        RabbitMqConnectionProvider connectionProvider,
        BookingAnalyticsStore store,
        ILogger<BookingAnalyticsSubscriber> logger)
        : base(options, logger, connectionProvider)
    {
        _store = store;
        _logger = logger;
    }

    protected override string SubscriberName => "TicketBooking.Analytics";
    protected override string QueueName => MessagingNames.AnalyticsQueue;
    protected override IReadOnlyCollection<string> BindingRoutingKeys => RoutingKeys;

    protected override Task HandleEventAsync(
        BookingLifecycleEvent lifecycleEvent,
        string routingKey,
        CancellationToken cancellationToken)
    {
        _store.Record(lifecycleEvent);

        _logger.LogInformation(
            "[AnalyticsAudit] {OccurredAt:O} | RoutingKey={RoutingKey} | Event={EventType} | Booking={BookingId} | User={UserId} | Qty={Quantity} | Status={Status}",
            lifecycleEvent.OccurredAt,
            routingKey,
            lifecycleEvent.EventType,
            lifecycleEvent.BookingId,
            lifecycleEvent.UserId,
            lifecycleEvent.Quantity,
            lifecycleEvent.Status);

        return Task.CompletedTask;
    }
}
