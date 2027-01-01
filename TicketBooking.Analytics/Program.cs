using Microsoft.Extensions.Options;
using TicketBooking.Analytics.Services;
using TicketBooking.Contracts.Messaging;
using TicketBooking.Messaging.Health;
using TicketBooking.Messaging.Observability;
using TicketBooking.Messaging.Options;
using TicketBooking.Messaging.RabbitMq;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<RabbitMqOptions>(
    builder.Configuration.GetSection(RabbitMqOptions.SectionName));

builder.Services.AddSingleton<RabbitMqConnectionProvider>();
builder.Services.AddSingleton<BookingAnalyticsStore>();
builder.Services.AddHostedService<BookingAnalyticsSubscriber>();
builder.Services.AddHealthChecks()
    .AddCheck<RabbitMqHealthCheck>("rabbitmq");

var app = builder.Build();

app.UseCorrelationId();
app.MapJsonHealthCheck("TicketBooking.Analytics");

app.MapGet("/", (IOptions<RabbitMqOptions> rabbitOptions) => Results.Ok(new
{
    service = "TicketBooking.Analytics",
    status = "running",
    pid = Environment.ProcessId,
    chapter = "Chapter 08 - Analytics Subscriber with Health Checks & Correlation ID",
    healthEndpoint = "/health",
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
