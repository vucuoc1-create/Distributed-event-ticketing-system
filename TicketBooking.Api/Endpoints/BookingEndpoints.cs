using Microsoft.Extensions.Options;
using TicketBooking.Api.Models;
using TicketBooking.Api.Options;
using TicketBooking.Api.Services;
using TicketBooking.Contracts.Messaging;
using TicketBooking.Grpc;
using TicketBooking.Messaging.Options;

namespace TicketBooking.Api.Endpoints;

public static class BookingEndpoints
{
    public static void MapTicketBookingEndpoints(this WebApplication app)
    {
        app.MapGet("/", (
            IOptions<GrpcClientOptions> grpcOptions,
            IOptions<RabbitMqOptions> rabbitMqOptions) => Results.Ok(new
        {
            service = "TicketBooking.Api",
            status = "running",
            version = "1.0.0",
            pid = Environment.ProcessId,
            chapter = "Chapter 08 - Distributed Operations, Health Checks, Retry & Idempotency",
            healthEndpoint = "/health",
            signalRHub = "/hubs/tickets",
            graphqlEndpoint = "/graphql",
            graphqlSchemaEndpoint = "/graphql/schema",
            grpcValidationTarget = grpcOptions.Value.BookingValidationUrl,
            rabbitMqHost = rabbitMqOptions.Value.HostName,
            rabbitMqQueue = rabbitMqOptions.Value.QueueName,
            rabbitMqEventsExchange = rabbitMqOptions.Value.EventsExchange,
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
            RabbitMqBookingPublisher publisher,
            ILoggerFactory loggerFactory,
            HttpContext httpContext) =>
            HandleCreateBookingAsync(request, store, grpcGateway, publisher, loggerFactory.CreateLogger("BookingEndpoints"), httpContext, "/bookings"));

        app.MapPost("/api/bookings", (
            CreateBookingRequest request,
            InMemoryBookingStore store,
            GrpcBookingValidationGateway grpcGateway,
            RabbitMqBookingPublisher publisher,
            ILoggerFactory loggerFactory,
            HttpContext httpContext) =>
            HandleCreateBookingAsync(request, store, grpcGateway, publisher, loggerFactory.CreateLogger("BookingEndpoints"), httpContext, "/api/bookings"));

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
        RabbitMqBookingPublisher publisher,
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

        var normalizedUserId = request.UserId.Trim();
        var idempotencyKey = httpContext.Request.Headers["Idempotency-Key"].FirstOrDefault()?.Trim();
        var correlationId = httpContext.TraceIdentifier;

        // 0. Kiểm tra Idempotency-Key tránh tạo trùng đơn khi client retry (Chapter 08)
        var idempotencyCheck = store.CheckIdempotency(idempotencyKey, request.EventId, normalizedUserId, request.Quantity);
        if (idempotencyCheck.Status == IdempotencyCheckStatus.Conflict)
        {
            logger.LogWarning(
                "[Idempotency] Xung đột Idempotency-Key={IdempotencyKey} với dữ liệu khác cho UserId={UserId}.",
                idempotencyKey, normalizedUserId);

            return Results.Conflict(new ApiError(
                "IDEMPOTENCY_KEY_CONFLICT",
                "Idempotency-Key đã được sử dụng cho một yêu cầu đặt vé khác."));
        }

        if (idempotencyCheck.Status == IdempotencyCheckStatus.Replayed && idempotencyCheck.ExistingBooking is not null)
        {
            logger.LogInformation(
                "[Idempotency] Trả lại kết quả đã xử lý trước đó cho IdempotencyKey={IdempotencyKey}, BookingId={BookingId}.",
                idempotencyKey, idempotencyCheck.ExistingBooking.Id);

            httpContext.Response.Headers["X-Idempotency-Replayed"] = "true";
            return Results.Accepted($"{baseRoute}/{idempotencyCheck.ExistingBooking.Id}", idempotencyCheck.ExistingBooking);
        }

        var ev = store.GetEvent(request.EventId);
        if (ev is null)
        {
            return Results.NotFound(new ApiError("EVENT_NOT_FOUND", $"Không tìm thấy sự kiện với mã ID = {request.EventId}."));
        }

        var priority = Math.Clamp(request.Priority <= 0 ? 1 : request.Priority, 1, 5);

        // 1. Gọi dịch vụ nội bộ gRPC (có deadline, retry backoff + jitter, Correlation ID)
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
            correlationId,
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

        // 2. Tạo đơn Pending và ghi nhận Idempotency-Key nguyên tử
        var now = DateTimeOffset.UtcNow;
        var candidateBooking = new BookingDto(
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

        var (added, booking) = store.AddBookingIdempotent(candidateBooking, idempotencyKey);
        if (!added)
        {
            httpContext.Response.Headers["X-Idempotency-Replayed"] = "true";
            return Results.Accepted($"{baseRoute}/{booking.Id}", booking);
        }

        // 3. Đưa job vào RabbitMQ và phát sự kiện BookingCreated kèm CorrelationId
        var job = new BookingJobMessage(
            BookingId: booking.Id,
            EventId: booking.EventId,
            EventTitle: booking.EventTitle,
            UserId: booking.UserId,
            Quantity: booking.Quantity,
            AvailableTicketsSnapshot: ev.AvailableTickets,
            TotalPrice: booking.TotalPrice,
            ValidationReference: reply.ValidationReference,
            Priority: priority,
            CreatedAt: now,
            CorrelationId: correlationId
        );

        var createdEvent = new BookingLifecycleEvent(
            MessageEventId: Guid.NewGuid(),
            EventType: "BookingCreated",
            Version: 1,
            BookingId: booking.Id,
            TicketEventId: booking.EventId,
            EventTitle: booking.EventTitle,
            UserId: booking.UserId,
            Quantity: booking.Quantity,
            TotalPrice: booking.TotalPrice,
            Status: booking.Status,
            Message: $"Đơn đặt vé {booking.Id} đã được tiếp nhận và đưa vào hàng đợi xử lý.",
            OccurredAt: now,
            SourceService: "TicketBooking.Api",
            CorrelationId: correlationId
        );

        var (published, publishError) = await publisher.TryPublishBookingCreatedAsync(
            job,
            createdEvent,
            httpContext.RequestAborted);

        if (!published)
        {
            store.RemoveBooking(booking.Id, idempotencyKey);
            return Results.Json(
                new ApiError("RABBITMQ_UNAVAILABLE", publishError ?? "Không thể gửi yêu cầu vào hàng đợi RabbitMQ."),
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        logger.LogInformation(
            "Đã tiếp nhận yêu cầu đặt vé: BookingId={BookingId}, EventId={EventId}, UserId={UserId}, TotalPrice={TotalPrice}, Priority={Priority}, IdempotencyKey={IdempotencyKey}, CorrelationId={CorrelationId}",
            booking.Id, booking.EventId, booking.UserId, booking.TotalPrice, priority, idempotencyKey ?? "none", correlationId);

        return Results.Accepted($"{baseRoute}/{booking.Id}", booking);
    }
}
