FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY protos/credits.proto protos/credits.proto
COPY docs/rental-availability.wsdl docs/rental-availability.wsdl
COPY src/ServiceA/RentalService.csproj src/ServiceA/
RUN dotnet restore src/ServiceA/RentalService.csproj

COPY src/ServiceA/ src/ServiceA/
RUN dotnet publish src/ServiceA/RentalService.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app

ENV ASPNETCORE_URLS=http://+:8080
ENV DOTNET_EnableDiagnostics=0

COPY --from=build /app/publish .
USER $APP_UID

EXPOSE 8080
ENTRYPOINT ["dotnet", "RentalService.dll"]
