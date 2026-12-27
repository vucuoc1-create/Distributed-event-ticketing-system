using Microsoft.Extensions.Options;
using TicketBooking.Contracts.Messaging;
using TicketBooking.Messaging.Options;
using TicketBooking.NotificationApi.Hubs;
using TicketBooking.NotificationApi.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<RabbitMqOptions>(
    builder.Configuration.GetSection(RabbitMqOptions.SectionName));

builder.Services.AddSignalR();
builder.Services.AddSingleton<NotificationStore>();
builder.Services.AddHostedService<BookingNotificationSubscriber>();

var app = builder.Build();

app.MapGet("/", (IOptions<RabbitMqOptions> rabbitOptions) => Results.Ok(new
{
    service = "TicketBooking.NotificationApi",
    status = "running",
    chapter = "Chapter 07 - Event-Driven Notification Subscriber & SignalR Bridge",
    signalRHub = "/hubs/notifications",
    subscribedQueue = MessagingNames.NotificationQueue,
    eventsExchange = rabbitOptions.Value.EventsExchange,
    timestamp = DateTimeOffset.UtcNow
}));

app.MapGet("/api/bookings/{bookingId:guid}/notifications", (Guid bookingId, NotificationStore store) =>
{
    var items = store.GetByBookingId(bookingId);
    return items is null || items.Count == 0
        ? Results.NotFound(new { code = "NOTIFICATIONS_NOT_FOUND", message = $"Chưa có thông báo cho đơn {bookingId}." })
        : Results.Ok(items);
});

app.MapHub<NotificationHub>("/hubs/notifications");

app.Run();
