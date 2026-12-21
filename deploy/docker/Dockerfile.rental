FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY contracts/credits.proto contracts/credits.proto
COPY contracts/rental-availability.wsdl contracts/rental-availability.wsdl
COPY src/RentalService/RentalService.csproj src/RentalService/
RUN dotnet restore src/RentalService/RentalService.csproj

COPY src/RentalService/ src/RentalService/
RUN dotnet publish src/RentalService/RentalService.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app

ENV ASPNETCORE_URLS=http://+:8080
ENV DOTNET_EnableDiagnostics=0

COPY --from=build /app/publish .
USER $APP_UID

EXPOSE 8080
ENTRYPOINT ["dotnet", "RentalService.dll"]
