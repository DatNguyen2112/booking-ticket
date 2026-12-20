FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY src/Booking.Api/Booking.Api.csproj src/Booking.Api/
RUN dotnet restore src/Booking.Api/Booking.Api.csproj
COPY src/ src/
RUN dotnet publish src/Booking.Api/Booking.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app .
USER $APP_UID
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "Booking.Api.dll"]
