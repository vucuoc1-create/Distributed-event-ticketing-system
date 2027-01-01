using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using TicketBooking.Contracts.Messaging;
using TicketBooking.Contracts.Notifications;
using TicketBooking.Messaging.Options;
using TicketBooking.Messaging.RabbitMq;
using TicketBooking.NotificationApi.Hubs;

namespace TicketBooking.NotificationApi.Services;

/// <summary>
/// Subscriber độc lập nhận sự kiện đặt vé từ RabbitMQ Topic Exchange
/// và chuyển tiếp tới máy khách qua SignalR Hub (Chapter 07 - Bridge Pattern).
/// </summary>
public sealed class BookingNotificationSubscriber : RabbitMqTopicSubscriberBase
{
    private static readonly string[] RoutingKeys =
    [
        MessagingNames.BookingProcessingRoutingKey,
        MessagingNames.BookingConfirmedRoutingKey,
        MessagingNames.BookingRejectedRoutingKey
    ];

    private readonly NotificationStore _store;
    private readonly IHubContext<NotificationHub> _hubContext;
    private readonly ILogger<BookingNotificationSubscriber> _logger;

    public BookingNotificationSubscriber(
        IOptions<RabbitMqOptions> options,
        RabbitMqConnectionProvider connectionProvider,
        NotificationStore store,
        IHubContext<NotificationHub> hubContext,
        ILogger<BookingNotificationSubscriber> logger)
        : base(options, logger, connectionProvider)
    {
        _store = store;
        _hubContext = hubContext;
        _logger = logger;
    }

    protected override string SubscriberName => "TicketBooking.NotificationApi";
    protected override string QueueName => MessagingNames.NotificationQueue;
    protected override IReadOnlyCollection<string> BindingRoutingKeys => RoutingKeys;

    protected override async Task HandleEventAsync(
        BookingLifecycleEvent lifecycleEvent,
        string routingKey,
        CancellationToken cancellationToken)
    {
        var notification = new BookingNotificationDto(
            BookingId: lifecycleEvent.BookingId,
            TicketEventId: lifecycleEvent.TicketEventId,
            EventTitle: lifecycleEvent.EventTitle,
            UserId: lifecycleEvent.UserId,
            Quantity: lifecycleEvent.Quantity,
            TotalPrice: lifecycleEvent.TotalPrice,
            Status: lifecycleEvent.Status,
            Message: lifecycleEvent.Message,
            UpdatedAt: lifecycleEvent.OccurredAt);

        _store.Add(notification);

        var groupName = NotificationGroups.ForBooking(lifecycleEvent.BookingId);
        await _hubContext.Clients
            .Group(groupName)
            .SendAsync("BookingNotification", notification, cancellationToken);

        _logger.LogInformation(
            "[NotificationApi] Đã lưu & đẩy SignalR cho Booking={BookingId}, Status={Status} (RoutingKey={RoutingKey}).",
            notification.BookingId, notification.Status, routingKey);
    }
}
