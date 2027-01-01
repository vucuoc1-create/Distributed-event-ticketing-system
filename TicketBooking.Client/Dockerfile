FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /app

COPY TicketBooking.Client/TicketBooking.Client.csproj TicketBooking.Client/
RUN dotnet restore TicketBooking.Client/TicketBooking.Client.csproj

COPY TicketBooking.Client/ TicketBooking.Client/
WORKDIR /app/TicketBooking.Client
RUN dotnet publish -c Release -o /out /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS runtime
WORKDIR /app
COPY --from=build /out .
ENTRYPOINT ["dotnet", "TicketBooking.Client.dll"]
