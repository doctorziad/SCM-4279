FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY protos/credits.proto protos/credits.proto
COPY assignment-config.json assignment-config.json
COPY src/ServiceB/CreditsService.csproj src/ServiceB/
RUN dotnet restore src/ServiceB/CreditsService.csproj

COPY src/ServiceB/ src/ServiceB/
RUN dotnet publish src/ServiceB/CreditsService.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app

ENV GRPC_PORT=50051
ENV DOTNET_EnableDiagnostics=0

COPY --from=build /app/publish .
USER $APP_UID

EXPOSE 50051
ENTRYPOINT ["dotnet", "CreditsService.dll"]
