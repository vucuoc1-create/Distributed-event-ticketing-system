using Grpc.Core;
using Microsoft.Extensions.Options;
using TicketBooking.Grpc;
using TicketBooking.GrpcService.Options;

namespace TicketBooking.GrpcService.Services;

/// <summary>
/// Dịch vụ gRPC nội bộ chịu trách nhiệm kiểm tra quy tắc đặt vé, tính phí dịch vụ
/// và xác thực bước xác nhận đơn hàng cho TicketBooking.Api.
/// </summary>
public sealed class BookingValidationGrpcService : BookingValidationService.BookingValidationServiceBase
{
    private const string ServiceIdentity = "TicketBooking.GrpcService";

    private readonly ILogger<BookingValidationGrpcService> _logger;
    private readonly ValidationRuleOptions _rules;

    public BookingValidationGrpcService(
        ILogger<BookingValidationGrpcService> logger,
        IOptions<ValidationRuleOptions> rules)
    {
        _logger = logger;
        _rules = rules.Value;
    }

    /// <summary>
    /// Kiểm tra tính hợp lệ của yêu cầu đặt vé theo chính sách hệ thống và tính toán tổng chi phí.
    /// </summary>
    public override async Task<ValidateBookingReply> ValidateAndPriceBooking(
        ValidateBookingRequest request,
        ServerCallContext context)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        var correlationId = context.RequestHeaders.GetValue("x-correlation-id") ?? string.Empty;
        using var scope = _logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = correlationId });

        if (request.EventId <= 0)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "EventId phải là số nguyên dương."));
        }

        if (string.IsNullOrWhiteSpace(request.UserId))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "UserId không được để trống."));
        }

        if (request.Quantity <= 0)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Số lượng vé đặt phải lớn hơn 0."));
        }

        if (request.UnitPrice < 0)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Đơn giá vé không hợp lệ."));
        }

        _logger.LogInformation(
            "[gRPC Validate] Nhận yêu cầu kiểm tra: EventId={EventId}, UserId={UserId}, Quantity={Quantity}, Available={Available}",
            request.EventId, request.UserId, request.Quantity, request.AvailableTickets);

        if (request.Quantity > _rules.MaxTicketsPerBooking)
        {
            _logger.LogWarning(
                "[gRPC Validate] Từ chối đơn do vượt giới hạn mỗi lần đặt: UserId={UserId}, Quantity={Quantity}, Max={Max}",
                request.UserId, request.Quantity, _rules.MaxTicketsPerBooking);

            return new ValidateBookingReply
            {
                IsApproved = false,
                ReasonCode = "MAX_TICKETS_PER_ORDER_EXCEEDED",
                Message = $"Mỗi lần đặt chỉ được tối đa {_rules.MaxTicketsPerBooking} vé (yêu cầu: {request.Quantity}).",
                UnitPrice = request.UnitPrice,
                ServiceFee = 0,
                TotalPrice = 0,
                ValidationReference = string.Empty,
                ValidatedBy = ServiceIdentity
            };
        }

        if (request.Quantity > request.AvailableTickets)
        {
            _logger.LogWarning(
                "[gRPC Validate] Từ chối đơn do không đủ vé: EventId={EventId}, Available={Available}, Requested={Requested}",
                request.EventId, request.AvailableTickets, request.Quantity);

            return new ValidateBookingReply
            {
                IsApproved = false,
                ReasonCode = "INSUFFICIENT_TICKETS",
                Message = $"Số vé còn lại không đủ (còn lại: {request.AvailableTickets}, yêu cầu: {request.Quantity}).",
                UnitPrice = request.UnitPrice,
                ServiceFee = 0,
                TotalPrice = 0,
                ValidationReference = string.Empty,
                ValidatedBy = ServiceIdentity
            };
        }

        var subtotal = Math.Round(request.UnitPrice * request.Quantity, 2, MidpointRounding.AwayFromZero);
        var serviceFee = Math.Round(subtotal * _rules.ServiceFeeRate, 2, MidpointRounding.AwayFromZero);
        var totalPrice = subtotal + serviceFee;
        var reference = $"VAL-{request.EventId}-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";

        _logger.LogInformation(
            "[gRPC Validate] Chấp thuận đơn: Reference={Reference}, Subtotal={Subtotal}, ServiceFee={ServiceFee}, TotalPrice={TotalPrice}",
            reference, subtotal, serviceFee, totalPrice);

        return await Task.FromResult(new ValidateBookingReply
        {
            IsApproved = true,
            ReasonCode = "APPROVED",
            Message = $"Hợp lệ cho sự kiện '{request.EventTitle}'.",
            UnitPrice = request.UnitPrice,
            ServiceFee = serviceFee,
            TotalPrice = totalPrice,
            ValidationReference = reference,
            ValidatedBy = ServiceIdentity
        });
    }

    /// <summary>
    /// Xác thực lại tồn kho và cấp mã phê duyệt trước khi đơn chuyển sang trạng thái Confirmed.
    /// </summary>
    public override Task<AuthorizeConfirmationReply> AuthorizeBookingConfirmation(
        AuthorizeConfirmationRequest request,
        ServerCallContext context)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        var correlationId = context.RequestHeaders.GetValue("x-correlation-id") ?? string.Empty;
        using var scope = _logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = correlationId });

        if (string.IsNullOrWhiteSpace(request.BookingId) || !Guid.TryParse(request.BookingId, out _))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "BookingId phải là GUID hợp lệ."));
        }

        if (request.Quantity <= 0 || request.Quantity > _rules.MaxTicketsPerBooking)
        {
            return Task.FromResult(new AuthorizeConfirmationReply
            {
                IsAuthorized = false,
                ReasonCode = "POLICY_VIOLATION",
                Message = "Số lượng vé không đáp ứng chính sách xác nhận đơn.",
                AuthorizationCode = string.Empty,
                AuthorizedBy = ServiceIdentity
            });
        }

        if (request.Quantity > request.AvailableTickets)
        {
            _logger.LogWarning(
                "[gRPC Authorize] Từ chối xác nhận Booking={BookingId} do hết vé (Available={Available}, Requested={Requested})",
                request.BookingId, request.AvailableTickets, request.Quantity);

            return Task.FromResult(new AuthorizeConfirmationReply
            {
                IsAuthorized = false,
                ReasonCode = "INSUFFICIENT_TICKETS",
                Message = "Đặt vé không thành công do vé đã được đặt hết trong quá trình xử lý.",
                AuthorizationCode = string.Empty,
                AuthorizedBy = ServiceIdentity
            });
        }

        var authCode = $"AUTH-{Guid.NewGuid().ToString("N")[..10].ToUpperInvariant()}";

        _logger.LogInformation(
            "[gRPC Authorize] Cấp phép xác nhận Booking={BookingId}, EventId={EventId}, AuthCode={AuthCode}",
            request.BookingId, request.EventId, authCode);

        return Task.FromResult(new AuthorizeConfirmationReply
        {
            IsAuthorized = true,
            ReasonCode = "AUTHORIZED",
            Message = $"Đã xác thực thành công qua {ServiceIdentity} (Mã: {authCode}).",
            AuthorizationCode = authCode,
            AuthorizedBy = ServiceIdentity
        });
    }
}
