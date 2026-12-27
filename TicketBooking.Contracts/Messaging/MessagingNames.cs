namespace TicketBooking.Contracts.Messaging;

/// <summary>
/// Định danh hàng đợi công việc (Chapter 06) và Topic Exchange / Queue sự kiện (Chapter 07).
/// </summary>
public static class MessagingNames
{
    // Chapter 06 - Work Queue (Point-to-point / Competing Consumers)
    public const string BookingJobsQueue = "ticketbooking.booking.jobs";

    // Chapter 07 - Event Bus (Topic Exchange Pub/Sub)
    public const string BookingEventsExchange = "ticketbooking.booking.events";

    public const string BookingCreatedRoutingKey = "booking.created";
    public const string BookingProcessingRoutingKey = "booking.processing";
    public const string BookingConfirmedRoutingKey = "booking.confirmed";
    public const string BookingRejectedRoutingKey = "booking.rejected";
    public const string AllBookingEventsPattern = "booking.*";

    // Queue riêng biệt cho từng dịch vụ subscriber độc lập
    public const string ApiProjectionQueue = "ticketbooking.api.booking-events";
    public const string NotificationQueue = "ticketbooking.notifications.booking-events";
    public const string AnalyticsQueue = "ticketbooking.analytics.booking-events";
}
