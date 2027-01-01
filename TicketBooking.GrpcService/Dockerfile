FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /app

COPY TicketBooking.GrpcService/TicketBooking.GrpcService.csproj TicketBooking.GrpcService/
RUN dotnet restore TicketBooking.GrpcService/TicketBooking.GrpcService.csproj

COPY TicketBooking.GrpcService/ TicketBooking.GrpcService/
WORKDIR /app/TicketBooking.GrpcService
RUN dotnet publish -c Release -o /out /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
ENV ASPNETCORE_URLS=http://+:8080
COPY --from=build /out .
EXPOSE 8080
ENTRYPOINT ["dotnet", "TicketBooking.GrpcService.dll"]
