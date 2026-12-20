namespace TicketBooking.Contracts.Messaging;

/// <summary>
/// Định danh tên hàng đợi RabbitMQ dùng chung giữa Producer (TicketBooking.Api) và Consumer (TicketBooking.Worker).
/// </summary>
public static class MessagingNames
{
    public const string BookingJobsQueue = "ticketbooking.booking.jobs";
}
