FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /app

COPY TicketBooking.Contracts/TicketBooking.Contracts.csproj TicketBooking.Contracts/
COPY TicketBooking.Messaging/TicketBooking.Messaging.csproj TicketBooking.Messaging/
COPY TicketBooking.NotificationApi/TicketBooking.NotificationApi.csproj TicketBooking.NotificationApi/
RUN dotnet restore TicketBooking.NotificationApi/TicketBooking.NotificationApi.csproj

COPY TicketBooking.Contracts/ TicketBooking.Contracts/
COPY TicketBooking.Messaging/ TicketBooking.Messaging/
COPY TicketBooking.NotificationApi/ TicketBooking.NotificationApi/
WORKDIR /app/TicketBooking.NotificationApi
RUN dotnet publish -c Release -o /out /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
ENV ASPNETCORE_URLS=http://+:8080
COPY --from=build /out .
EXPOSE 8080
ENTRYPOINT ["dotnet", "TicketBooking.NotificationApi.dll"]
