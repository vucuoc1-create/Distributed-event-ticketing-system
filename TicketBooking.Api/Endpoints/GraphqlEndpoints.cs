using TicketBooking.Api.GraphQL;
using TicketBooking.Api.Models;
using TicketBooking.Api.Services;

namespace TicketBooking.Api.Endpoints;

public static class GraphqlEndpoints
{
    public static void MapGraphqlEndpoints(this WebApplication app)
    {
        app.MapGet("/graphql/schema", () => Results.Text(TicketGraphqlExecutor.SchemaSdl, "text/plain"));

        app.MapPost("/graphql", (
            GraphqlRequest request,
            InMemoryBookingStore store,
            TicketGraphqlExecutor executor,
            ILoggerFactory loggerFactory) =>
        {
            var logger = loggerFactory.CreateLogger("GraphqlEndpoints");
            var (eventsSnapshot, bookingsSnapshot) = store.GetSnapshot();
            var response = executor.Execute(request.Query, eventsSnapshot, bookingsSnapshot);

            if (response.HasErrors)
            {
                logger.LogWarning("GraphQL query failed: Errors={Errors}", string.Join(" | ", response.Errors!));
                return Results.BadRequest(response);
            }

            logger.LogInformation("GraphQL query executed successfully.");
            return Results.Ok(response);
        });
    }
}
