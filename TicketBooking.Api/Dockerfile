FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /app

COPY TicketBooking.Contracts/TicketBooking.Contracts.csproj TicketBooking.Contracts/
COPY TicketBooking.Messaging/TicketBooking.Messaging.csproj TicketBooking.Messaging/
COPY TicketBooking.Api/TicketBooking.Api.csproj TicketBooking.Api/
COPY TicketBooking.GrpcService/Protos/ TicketBooking.GrpcService/Protos/
RUN dotnet restore TicketBooking.Api/TicketBooking.Api.csproj

COPY TicketBooking.Contracts/ TicketBooking.Contracts/
COPY TicketBooking.Messaging/ TicketBooking.Messaging/
COPY TicketBooking.Api/ TicketBooking.Api/
WORKDIR /app/TicketBooking.Api
RUN dotnet publish -c Release -o /out /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
ENV ASPNETCORE_URLS=http://+:8080
COPY --from=build /out .
EXPOSE 8080
ENTRYPOINT ["dotnet", "TicketBooking.Api.dll"]
