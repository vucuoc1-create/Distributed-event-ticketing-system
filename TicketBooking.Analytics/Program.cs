using Microsoft.Extensions.Options;
using TicketBooking.Analytics.Services;
using TicketBooking.Contracts.Messaging;
using TicketBooking.Messaging.Options;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<RabbitMqOptions>(
    builder.Configuration.GetSection(RabbitMqOptions.SectionName));

builder.Services.AddSingleton<BookingAnalyticsStore>();
builder.Services.AddHostedService<BookingAnalyticsSubscriber>();

var app = builder.Build();

app.MapGet("/", (IOptions<RabbitMqOptions> rabbitOptions) => Results.Ok(new
{
    service = "TicketBooking.Analytics",
    status = "running",
    chapter = "Chapter 07 - Event-Driven Analytics & Audit Subscriber",
    subscribedQueue = MessagingNames.AnalyticsQueue,
    subscribedPattern = MessagingNames.AllBookingEventsPattern,
    eventsExchange = rabbitOptions.Value.EventsExchange,
    timestamp = DateTimeOffset.UtcNow
}));

app.MapGet("/analytics/summary", (BookingAnalyticsStore store) =>
    Results.Ok(store.GetSummary()));

app.MapGet("/analytics/events", (BookingAnalyticsStore store) =>
    Results.Ok(store.GetRecentEvents()));

app.Run();
