using Microsoft.Extensions.Options;
using TicketBooking.Contracts.Messaging;
using TicketBooking.Messaging.Health;
using TicketBooking.Messaging.Observability;
using TicketBooking.Messaging.Options;
using TicketBooking.Messaging.RabbitMq;
using TicketBooking.NotificationApi.Hubs;
using TicketBooking.NotificationApi.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<RabbitMqOptions>(
    builder.Configuration.GetSection(RabbitMqOptions.SectionName));

builder.Services.AddSignalR();
builder.Services.AddSingleton<RabbitMqConnectionProvider>();
builder.Services.AddSingleton<NotificationStore>();
builder.Services.AddHostedService<BookingNotificationSubscriber>();
builder.Services.AddHealthChecks()
    .AddCheck<RabbitMqHealthCheck>("rabbitmq");

var app = builder.Build();

app.UseCorrelationId();
app.MapJsonHealthCheck("TicketBooking.NotificationApi");

app.MapGet("/", (IOptions<RabbitMqOptions> rabbitOptions) => Results.Ok(new
{
    service = "TicketBooking.NotificationApi",
    status = "running",
    pid = Environment.ProcessId,
    chapter = "Chapter 08 - Notification Subscriber with Health Checks & Correlation ID",
    healthEndpoint = "/health",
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
