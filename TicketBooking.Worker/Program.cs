using Grpc.Net.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Polly;
using TicketBooking.Grpc;
using TicketBooking.Messaging.Options;
using TicketBooking.Messaging.RabbitMq;
using TicketBooking.Worker.Options;
using TicketBooking.Worker.Services;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.Configure<RabbitMqOptions>(
    builder.Configuration.GetSection(RabbitMqOptions.SectionName));
builder.Services.Configure<WorkerServiceOptions>(
    builder.Configuration.GetSection(WorkerServiceOptions.SectionName));

// Cấu hình HTTP Client với Timeout + Retry Exponential Backoff & Jitter (Chapter 08 - Mã nguồn 8.10)
builder.Services.AddHttpClient<BookingApiReadClient>((provider, client) =>
{
    var options = provider.GetRequiredService<IOptions<WorkerServiceOptions>>().Value;
    client.BaseAddress = new Uri(options.ApiBaseUrl.TrimEnd('/'));
    client.Timeout = TimeSpan.FromSeconds(5);
})
.AddStandardResilienceHandler(options =>
{
    options.Retry.MaxRetryAttempts = 3;
    options.Retry.BackoffType = DelayBackoffType.Exponential;
    options.Retry.UseJitter = true;
    options.AttemptTimeout.Timeout = TimeSpan.FromSeconds(3);
});

builder.Services.AddSingleton(provider =>
{
    var options = provider.GetRequiredService<IOptions<WorkerServiceOptions>>().Value;
    return GrpcChannel.ForAddress(options.GrpcValidationUrl);
});
builder.Services.AddSingleton(provider =>
    new BookingValidationService.BookingValidationServiceClient(
        provider.GetRequiredService<GrpcChannel>()));

builder.Services.AddSingleton<RabbitMqConnectionProvider>();
builder.Services.AddSingleton<RabbitMqTopicEventPublisher>();
builder.Services.AddHostedService<BookingQueueConsumerWorker>();

var host = builder.Build();
await host.RunAsync();
