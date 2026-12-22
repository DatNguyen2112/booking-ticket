FROM mcr.microsoft.com/dotnet/sdk:6.0 AS build
WORKDIR /src
COPY src/Booking.Api/Booking.Api.csproj src/Booking.Api/
RUN dotnet restore src/Booking.Api/Booking.Api.csproj
COPY src/ src/
RUN dotnet publish src/Booking.Api/Booking.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:6.0 AS runtime
WORKDIR /app
COPY --from=build /app .
# The built-in non-root user ($APP_UID) only exists in .NET 8+ images.
RUN useradd --uid 1654 --no-create-home app
USER 1654
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "Booking.Api.dll"]
