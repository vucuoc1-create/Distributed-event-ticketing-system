FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /app

COPY TicketBooking.Contracts/TicketBooking.Contracts.csproj TicketBooking.Contracts/
COPY TicketBooking.Messaging/TicketBooking.Messaging.csproj TicketBooking.Messaging/
COPY TicketBooking.Worker/TicketBooking.Worker.csproj TicketBooking.Worker/
COPY TicketBooking.GrpcService/Protos/ TicketBooking.GrpcService/Protos/
RUN dotnet restore TicketBooking.Worker/TicketBooking.Worker.csproj

COPY TicketBooking.Contracts/ TicketBooking.Contracts/
COPY TicketBooking.Messaging/ TicketBooking.Messaging/
COPY TicketBooking.Worker/ TicketBooking.Worker/
WORKDIR /app/TicketBooking.Worker
RUN dotnet publish -c Release -o /out /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /out .
ENTRYPOINT ["dotnet", "TicketBooking.Worker.dll"]
