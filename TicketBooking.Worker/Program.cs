using Grpc.Net.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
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

builder.Services.AddHttpClient<BookingApiReadClient>((provider, client) =>
{
    var options = provider.GetRequiredService<IOptions<WorkerServiceOptions>>().Value;
    client.BaseAddress = new Uri(options.ApiBaseUrl.TrimEnd('/'));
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
