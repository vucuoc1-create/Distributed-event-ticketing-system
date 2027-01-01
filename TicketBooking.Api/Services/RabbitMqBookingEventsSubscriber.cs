using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using TicketBooking.Api.Hubs;
using TicketBooking.Api.Models;
using TicketBooking.Contracts.Messaging;
using TicketBooking.Messaging.Options;
using TicketBooking.Messaging.RabbitMq;

namespace TicketBooking.Api.Services;

/// <summary>
/// Subscriber của TicketBooking.Api lắng nghe các sự kiện từ Worker qua Topic Exchange
/// để cập nhật trạng thái đơn, trừ tồn kho và đẩy thông báo SignalR (Chapter 07).
/// </summary>
public sealed class RabbitMqBookingEventsSubscriber : RabbitMqTopicSubscriberBase
{
    private static readonly string[] RoutingKeys =
    [
        MessagingNames.BookingProcessingRoutingKey,
        MessagingNames.BookingConfirmedRoutingKey,
        MessagingNames.BookingRejectedRoutingKey
    ];

    private readonly InMemoryBookingStore _store;
    private readonly IHubContext<TicketHub> _hubContext;
    private readonly ILogger<RabbitMqBookingEventsSubscriber> _logger;

    public RabbitMqBookingEventsSubscriber(
        IOptions<RabbitMqOptions> options,
        RabbitMqConnectionProvider connectionProvider,
        InMemoryBookingStore store,
        IHubContext<TicketHub> hubContext,
        ILogger<RabbitMqBookingEventsSubscriber> logger)
        : base(options, logger, connectionProvider)
    {
        _store = store;
        _hubContext = hubContext;
        _logger = logger;
    }

    protected override string SubscriberName => "TicketBooking.Api.ProjectionSubscriber";
    protected override string QueueName => MessagingNames.ApiProjectionQueue;
    protected override IReadOnlyCollection<string> BindingRoutingKeys => RoutingKeys;

    protected override async Task HandleEventAsync(
        BookingLifecycleEvent lifecycleEvent,
        string routingKey,
        CancellationToken cancellationToken)
    {
        var existing = _store.GetBooking(lifecycleEvent.BookingId);
        if (existing is null)
        {
            _logger.LogWarning(
                "[API Projection] Không tìm thấy Booking={BookingId} trong bộ nhớ cho sự kiện {EventType}.",
                lifecycleEvent.BookingId, lifecycleEvent.EventType);
            return;
        }

        if (existing.Status is "Confirmed" or "Rejected")
        {
            return;
        }

        string nextStatus;
        string notifyMessage = lifecycleEvent.Message;

        switch (lifecycleEvent.EventType)
        {
            case "BookingProcessing":
                nextStatus = "Processing";
                break;

            case "BookingConfirmed":
                if (_store.TryConfirmAndDeductTickets(lifecycleEvent.BookingId, out var confirmedEvent, out var confirmedBooking)
                    && confirmedEvent is not null
                    && confirmedBooking is not null)
                {
                    nextStatus = "Confirmed";
                    notifyMessage = $"Đặt vé thành công! Đã xác nhận {confirmedBooking.Quantity} vé cho '{confirmedEvent.Title}'. {lifecycleEvent.Message}";
                }
                else
                {
                    nextStatus = "Rejected";
                    notifyMessage = "Đặt vé không thành công do số vé còn lại vừa thay đổi trong lúc xác nhận.";
                }
                break;

            case "BookingRejected":
                nextStatus = "Rejected";
                break;

            default:
                return;
        }

        var updated = _store.UpdateBookingStatus(lifecycleEvent.BookingId, nextStatus, lifecycleEvent.OccurredAt);
        if (updated is null)
        {
            return;
        }

        _logger.LogInformation(
            "[API Projection] Cập nhật Booking={BookingId} -> Status={Status} từ sự kiện {RoutingKey}.",
            updated.Id, updated.Status, routingKey);

        var statusMessage = new BookingStatusMessage(
            BookingId: updated.Id,
            Status: updated.Status,
            Message: notifyMessage,
            UpdatedAt: updated.UpdatedAt);

        var groupName = BookingGroups.ForBooking(updated.Id);
        await _hubContext.Clients.Group(groupName).SendAsync("BookingStatusChanged", statusMessage, cancellationToken);
    }
}
