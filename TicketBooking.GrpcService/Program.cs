using TicketBooking.GrpcService.Options;
using TicketBooking.GrpcService.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<ValidationRuleOptions>(
    builder.Configuration.GetSection(ValidationRuleOptions.SectionName));

builder.Services.AddGrpc();

var app = builder.Build();

app.MapGrpcService<BookingValidationGrpcService>();

app.MapGet("/", () =>
    "TicketBooking.GrpcService đang chạy (HTTP/2). Dịch vụ nội bộ chỉ giao tiếp qua gRPC.");

app.Run();
