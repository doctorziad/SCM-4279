FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY contracts/credits.proto contracts/credits.proto
COPY src/CreditsService/CreditsService.csproj src/CreditsService/
RUN dotnet restore src/CreditsService/CreditsService.csproj

COPY src/CreditsService/ src/CreditsService/
RUN dotnet publish src/CreditsService/CreditsService.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app

ENV GRPC_PORT=50051
ENV DOTNET_EnableDiagnostics=0

COPY --from=build /app/publish .
USER $APP_UID

EXPOSE 50051
ENTRYPOINT ["dotnet", "CreditsService.dll"]
