using Grpc.Net.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using TicketBooking.Grpc;
using TicketBooking.Worker.Options;
using TicketBooking.Worker.Services;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.Configure<RabbitMqWorkerOptions>(
    builder.Configuration.GetSection(RabbitMqWorkerOptions.SectionName));
builder.Services.Configure<WorkerServiceOptions>(
    builder.Configuration.GetSection(WorkerServiceOptions.SectionName));

builder.Services.AddHttpClient<BookingApiSyncClient>((provider, client) =>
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

builder.Services.AddHostedService<BookingQueueConsumerWorker>();

var host = builder.Build();
await host.RunAsync();
