using Grpc.Net.Client;
using Microsoft.Extensions.Options;
using TicketBooking.Api.Endpoints;
using TicketBooking.Api.GraphQL;
using TicketBooking.Api.Hubs;
using TicketBooking.Api.Options;
using TicketBooking.Api.Services;
using TicketBooking.Grpc;
using TicketBooking.Messaging.Options;
using TicketBooking.Messaging.RabbitMq;

var builder = WebApplication.CreateBuilder(args);

// Tách cấu hình gRPC & RabbitMQ khỏi mã nguồn (đọc từ appsettings / biến môi trường)
builder.Services.Configure<GrpcClientOptions>(
    builder.Configuration.GetSection(GrpcClientOptions.SectionName));
builder.Services.Configure<RabbitMqOptions>(
    builder.Configuration.GetSection(RabbitMqOptions.SectionName));

// Đăng ký kênh và client stub gRPC sinh từ booking_validation.proto (Chapter 05)
builder.Services.AddSingleton(provider =>
{
    var options = provider.GetRequiredService<IOptions<GrpcClientOptions>>().Value;
    return GrpcChannel.ForAddress(options.BookingValidationUrl);
});
builder.Services.AddSingleton(provider =>
    new BookingValidationService.BookingValidationServiceClient(
        provider.GetRequiredService<GrpcChannel>()));
builder.Services.AddSingleton<GrpcBookingValidationGateway>();

// Đăng ký hạ tầng RabbitMQ (Chapter 06 & 07): Producer + Subscriber cập nhật trạng thái nội bộ
builder.Services.AddSingleton<RabbitMqConnectionProvider>();
builder.Services.AddSingleton<RabbitMqTopicEventPublisher>();
builder.Services.AddSingleton<RabbitMqBookingPublisher>();
builder.Services.AddHostedService<RabbitMqBookingEventsSubscriber>();

// Đăng ký kho dữ liệu, SignalR (Chapter 03) và GraphQL (Chapter 04)
builder.Services.AddSingleton<InMemoryBookingStore>();
builder.Services.AddSingleton<TicketGraphqlExecutor>();
builder.Services.AddSignalR();

var app = builder.Build();

app.MapTicketBookingEndpoints();
app.MapGraphqlEndpoints();
app.MapHub<TicketHub>("/hubs/tickets");
app.MapHub<TicketHub>("/hubs/bookings");

app.Run();
