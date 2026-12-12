using Microsoft.Extensions.Options;
using TicketBooking.Api.Models;
using TicketBooking.Api.Options;
using TicketBooking.Api.Services;
using TicketBooking.Grpc;

namespace TicketBooking.Api.Endpoints;

public static class BookingEndpoints
{
    public static void MapTicketBookingEndpoints(this WebApplication app)
    {
        app.MapGet("/", (IOptions<GrpcClientOptions> grpcOptions) => Results.Ok(new
        {
            service = "TicketBooking.Api",
            status = "running",
            version = "1.0.0",
            chapter = "Chapter 05 - Service-to-Service Communication with gRPC",
            signalRHub = "/hubs/tickets",
            graphqlEndpoint = "/graphql",
            graphqlSchemaEndpoint = "/graphql/schema",
            grpcValidationTarget = grpcOptions.Value.BookingValidationUrl,
            timestamp = DateTimeOffset.UtcNow
        }));

        app.MapGet("/events", GetAllEvents);
        app.MapGet("/api/events", GetAllEvents);

        app.MapGet("/events/{id:int}", GetEventById);
        app.MapGet("/api/events/{id:int}", GetEventById);

        app.MapPost("/bookings", (
            CreateBookingRequest request,
            InMemoryBookingStore store,
            GrpcBookingValidationGateway grpcGateway,
            BookingProcessingService processor,
            ILoggerFactory loggerFactory,
            HttpContext httpContext) =>
            HandleCreateBookingAsync(request, store, grpcGateway, processor, loggerFactory.CreateLogger("BookingEndpoints"), httpContext, "/bookings"));

        app.MapPost("/api/bookings", (
            CreateBookingRequest request,
            InMemoryBookingStore store,
            GrpcBookingValidationGateway grpcGateway,
            BookingProcessingService processor,
            ILoggerFactory loggerFactory,
            HttpContext httpContext) =>
            HandleCreateBookingAsync(request, store, grpcGateway, processor, loggerFactory.CreateLogger("BookingEndpoints"), httpContext, "/api/bookings"));

        app.MapGet("/bookings/{id:guid}", GetBookingById);
        app.MapGet("/api/bookings/{id:guid}", GetBookingById);

        app.MapGet("/users/{userId}/bookings", GetUserBookings);
        app.MapGet("/api/users/{userId}/bookings", GetUserBookings);
    }

    private static IResult GetAllEvents(InMemoryBookingStore store) =>
        Results.Ok(store.GetEvents());

    private static IResult GetEventById(int id, InMemoryBookingStore store)
    {
        var ev = store.GetEvent(id);
        return ev is null
            ? Results.NotFound(new ApiError("EVENT_NOT_FOUND", $"Không tìm thấy sự kiện với mã ID = {id}."))
            : Results.Ok(ev);
    }

    private static IResult GetBookingById(Guid id, InMemoryBookingStore store)
    {
        var booking = store.GetBooking(id);
        return booking is null
            ? Results.NotFound(new ApiError("BOOKING_NOT_FOUND", $"Không tìm thấy yêu cầu đặt vé với mã {id}."))
            : Results.Ok(booking);
    }

    private static IResult GetUserBookings(string userId, InMemoryBookingStore store) =>
        Results.Ok(store.GetUserBookings(userId));

    private static async Task<IResult> HandleCreateBookingAsync(
        CreateBookingRequest request,
        InMemoryBookingStore store,
        GrpcBookingValidationGateway grpcGateway,
        BookingProcessingService processor,
        ILogger logger,
        HttpContext httpContext,
        string baseRoute)
    {
        if (string.IsNullOrWhiteSpace(request.UserId))
        {
            return Results.BadRequest(new ApiError("INVALID_USER", "Mã người dùng (UserId) không được để trống."));
        }

        if (request.Quantity <= 0)
        {
            return Results.BadRequest(new ApiError("INVALID_QUANTITY", "Số lượng vé đặt phải lớn hơn 0."));
        }

        var ev = store.GetEvent(request.EventId);
        if (ev is null)
        {
            return Results.NotFound(new ApiError("EVENT_NOT_FOUND", $"Không tìm thấy sự kiện với mã ID = {request.EventId}."));
        }

        var normalizedUserId = request.UserId.Trim();

        // Gọi dịch vụ nội bộ gRPC để kiểm tra chính sách đặt vé và tính tổng chi phí (Chapter 05)
        var validationResult = await grpcGateway.ValidateAndPriceBookingAsync(
            new ValidateBookingRequest
            {
                EventId = ev.Id,
                EventTitle = ev.Title,
                UserId = normalizedUserId,
                Quantity = request.Quantity,
                AvailableTickets = ev.AvailableTickets,
                UnitPrice = (double)ev.TicketPrice
            },
            httpContext.RequestAborted);

        if (!validationResult.IsSuccess || validationResult.Value is null)
        {
            return Results.Json(
                new ApiError(validationResult.ErrorCode, validationResult.ErrorMessage),
                statusCode: validationResult.HttpStatusCode);
        }

        var reply = validationResult.Value;
        if (!reply.IsApproved)
        {
            logger.LogWarning(
                "Đơn đặt vé bị từ chối bởi {ValidatedBy}: EventId={EventId}, UserId={UserId}, Reason={Reason}",
                reply.ValidatedBy, ev.Id, normalizedUserId, reply.ReasonCode);

            return Results.BadRequest(new ApiError(reply.ReasonCode, reply.Message));
        }

        var now = DateTimeOffset.UtcNow;
        var booking = new BookingDto(
            Id: Guid.NewGuid(),
            EventId: ev.Id,
            EventTitle: ev.Title,
            UserId: normalizedUserId,
            Quantity: request.Quantity,
            TotalPrice: Convert.ToDecimal(reply.TotalPrice),
            Status: "Pending",
            CreatedAt: now,
            UpdatedAt: now
        );

        store.AddBooking(booking);

        logger.LogInformation(
            "Đã tiếp nhận yêu cầu đặt vé: BookingId={BookingId}, EventId={EventId}, UserId={UserId}, TotalPrice={TotalPrice}, GrpcRef={ValidationReference}, Status=Pending",
            booking.Id, booking.EventId, booking.UserId, booking.TotalPrice, reply.ValidationReference);

        processor.EnqueueProcessing(booking.Id);

        return Results.Created($"{baseRoute}/{booking.Id}", booking);
    }
}
