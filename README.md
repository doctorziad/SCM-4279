# SCM-4279 — Equipment: Rental / Rental Credits

Individual Software Configuration Management assignment repository implemented in C# / .NET 8 using ASP.NET Core, gRPC (HTTP/2), CoreWCF SOAP 1.1, WebSockets, and JWT Bearer authentication.

## 1. Assignment Parameters & Business Rules

| Parameter | Value |
|---|---|
| Student ID | `4278` |
| Assignment Number (`N`) | `4279` |
| Project | `Equipment: Rental / Rental credits` |
| Repository | `SCM-4279` |
| Kubernetes Namespace | `scm-4279` |
| Service A Image (Rental / Transactions) | `rental-service-4279:1.0` |
| Service B Image (Credits / Availability) | `credits-service-4279:1.0` |
| Seed Capacity `4279-R1` | `4299` |
| Seed Capacity `4279-R2` | `4304` |
| Seed Capacity `4279-R3` | `4309` |
| Cost Formula | `cost = quantity * days` |
| Valid Boundaries | `quantity >= 1`, `1 <= days <= 4` (inclusive) |
| Duplicate Release Protection | Enabled (second release rejected with `AlreadyExists` / HTTP `409` without altering capacity) |
| Failure Mode | Fail-closed (if gRPC fails or rejects, no transaction is created, updated, or deleted) |

## 2. Repository Structure

```text
SCM-4279/
├── assignment-config.json
├── SCM-4279.sln
├── Jenkinsfile
├── contracts/
│   ├── credits.proto
│   └── rental-availability.wsdl
├── src/
│   ├── CreditsService/         # Service B: gRPC HTTP/2 server (port 50051)
│   ├── RentalService/          # Service A: REST, SOAP 1.1, WS, Swagger, JWT auth (port 8080)
│   ├── TokenGenerator/         # Local CLI for dummy Admin/User JWTs (key from env/args)
│   └── WsClient/               # Console WebSocket subscriber test client
├── tests/
│   └── Scm4279.Tests/          # xUnit unit & end-to-end integration tests
├── deploy/
│   ├── docker/
│   │   ├── Dockerfile.credits
│   │   └── Dockerfile.rental
│   └── k8s/
│       ├── namespace.yaml
│       ├── credits-deployment.yaml
│       ├── rental-deployment.yaml
│       └── secret.yaml.example # Placeholder only (never commit secret.yaml)
├── scripts/
│   ├── build-test-deploy.ps1   # Stop-on-failure build/test/Docker/kind/K8s pipeline
│   └── capture-evidence.ps1    # Automated logs + Edge headless browser screenshots
└── docs/
    └── evidence/               # Auto-populated logs, screenshots & manual checklist
```

## 3. Dependencies & Versions

- **.NET SDK**: `8.0.x` (verified with `8.0.428`)
- **CreditsService (`src/CreditsService`)**:
  - `Grpc.AspNetCore` `2.67.0`
- **RentalService (`src/RentalService`)**:
  - `CoreWCF.Http` `1.9.2`
  - `CoreWCF.Primitives` `1.9.2`
  - `Grpc.Net.ClientFactory` `2.67.0`
  - `Google.Protobuf` `3.29.3`
  - `Grpc.Tools` `2.67.0`
  - `Microsoft.AspNetCore.Authentication.JwtBearer` `8.0.11`
  - `Microsoft.IdentityModel.JsonWebTokens` `8.19.1` (aligned with `CoreWCF.Primitives` `1.9.2`)
  - `Microsoft.IdentityModel.Protocols.OpenIdConnect` `8.19.1`
  - `System.IdentityModel.Tokens.Jwt` `8.19.1`
  - `Swashbuckle.AspNetCore` `7.2.0`
- **TokenGenerator (`src/TokenGenerator`)**:
  - `System.IdentityModel.Tokens.Jwt` `8.19.1`
- **Scm4279.Tests (`tests/Scm4279.Tests`)**:
  - `Microsoft.NET.Test.Sdk` `17.12.0`
  - `xunit` `2.9.2`
  - `xunit.runner.visualstudio` `2.8.2`
  - `System.IdentityModel.Tokens.Jwt` `8.19.1`

## 4. Security Notice (Zero Hardcoded Secrets)

No signing keys, passwords, or tokens are hardcoded or committed. Runtime configuration is injected via environment variables or a Kubernetes `Secret` (`scm-4279-secrets`):

- `JWT_SIGNING_KEY` (minimum 32 bytes for HS256)
- `JWT_ISSUER` (e.g., `scm-4279-issuer`)
- `JWT_AUDIENCE` (e.g., `scm-4279-api`)
- `CREDITS_GRPC_URL` (e.g., `http://localhost:50051` locally, `http://credits-service-4279:50051` in K8s)

Role-based access control:
- `POST /api/rentals`, `GET /api/rentals/{id}`, `WS /ws/rentals`: valid `User` or `Admin` JWT
- `PUT /api/rentals/{id}`, `DELETE /api/rentals/{id}`, `POST /api/admin/reset`: `Admin` role only (`403 Forbidden` for `User`)
- Missing/invalid/expired JWT: `401 Unauthorized` on REST and handshake rejection on WebSocket
- SOAP (`/soap/rental-availability`) and gRPC (`50051`) are internal only (no public Ingress).

## 5. Setup & Running Tests (Windows)

If `dotnet` on your `PATH` points only to the runtime (without SDK), invoke `$env:USERPROFILE\.dotnet\dotnet.exe` (PowerShell) or `"%USERPROFILE%\.dotnet\dotnet.exe"` (CMD).

### PowerShell
```powershell
$dotnet = if (Get-Command dotnet -ErrorAction SilentlyContinue -and (& dotnet --list-sdks)) { "dotnet" } else { "$env:USERPROFILE\.dotnet\dotnet.exe" }
& $dotnet restore SCM-4279.sln
& $dotnet build SCM-4279.sln -c Release --no-restore
& $dotnet test SCM-4279.sln -c Release --no-build --verbosity normal
```

### Windows CMD
```cmd
"%USERPROFILE%\.dotnet\dotnet.exe" restore SCM-4279.sln
"%USERPROFILE%\.dotnet\dotnet.exe" build SCM-4279.sln -c Release --no-restore
"%USERPROFILE%\.dotnet\dotnet.exe" test SCM-4279.sln -c Release --no-build --verbosity normal
```

## 6. Generating Dummy JWT Tokens

### PowerShell
```powershell
# Generate a random 32-byte key in memory (never commit it)
$bytes = New-Object byte[] 32
[System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
$env:JWT_SIGNING_KEY = [Convert]::ToBase64String($bytes)
$env:JWT_ISSUER      = "scm-4279-issuer"
$env:JWT_AUDIENCE    = "scm-4279-api"

# Print JSON containing both Admin and User tokens
dotnet run --project src/TokenGenerator

# Capture individual raw tokens into session variables
$ADMIN_TOKEN = dotnet run --project src/TokenGenerator -- --role Admin --raw
$USER_TOKEN  = dotnet run --project src/TokenGenerator -- --role User --raw
```

### Windows CMD
```cmd
set JWT_SIGNING_KEY=<paste-a-random-32+-byte-key-here>
set JWT_ISSUER=scm-4279-issuer
set JWT_AUDIENCE=scm-4279-api
dotnet run --project src/TokenGenerator -- --role Admin
dotnet run --project src/TokenGenerator -- --role User
```

## 7. Running Locally (Two Terminals)

### PowerShell
```powershell
# Terminal 1 — Service B (gRPC HTTP/2 on port 50051)
$env:GRPC_PORT = "50051"
dotnet run --project src/CreditsService

# Terminal 2 — Service A (REST, SOAP 1.1, WS, Swagger on port 8080)
$env:ASPNETCORE_URLS  = "http://localhost:8080"
$env:CREDITS_GRPC_URL = "http://localhost:50051"
$env:JWT_SIGNING_KEY  = "<same-key-as-token-generator>"
$env:JWT_ISSUER       = "scm-4279-issuer"
$env:JWT_AUDIENCE     = "scm-4279-api"
dotnet run --project src/RentalService
```

### Windows CMD
```cmd
REM Terminal 1 — Service B
set GRPC_PORT=50051
dotnet run --project src/CreditsService

REM Terminal 2 — Service A
set ASPNETCORE_URLS=http://localhost:8080
set CREDITS_GRPC_URL=http://localhost:50051
set JWT_SIGNING_KEY=<same-key-as-token-generator>
set JWT_ISSUER=scm-4279-issuer
set JWT_AUDIENCE=scm-4279-api
dotnet run --project src/RentalService
```

Open Swagger UI at `http://localhost:8080/swagger` and WSDL at `http://localhost:8080/soap/rental-availability?wsdl`.

### WebSocket Console Test Client
```powershell
dotnet run --project src/WsClient -- --url ws://localhost:8080/ws/rentals --resource 4279-R1 --token $USER_TOKEN
```

```cmd
dotnet run --project src/WsClient -- --url ws://localhost:8080/ws/rentals --resource 4279-R1 --token %USER_TOKEN%
```

## 8. Docker, kind & Kubernetes (`scm-4279`)

### Build & Load Versioned Images
```powershell
docker build -f deploy/docker/Dockerfile.credits -t credits-service-4279:1.0 .
docker build -f deploy/docker/Dockerfile.rental  -t rental-service-4279:1.0 .

# If using kind:
kind load docker-image credits-service-4279:1.0
kind load docker-image rental-service-4279:1.0
```

### Create Runtime Secret & Deploy
```powershell
kubectl apply -f deploy/k8s/namespace.yaml

# Create Secret directly (never commit real keys to Git)
kubectl create secret generic scm-4279-secrets -n scm-4279 `
  --from-literal=JWT_SIGNING_KEY="$env:JWT_SIGNING_KEY" `
  --from-literal=JWT_ISSUER="scm-4279-issuer" `
  --from-literal=JWT_AUDIENCE="scm-4279-api"

kubectl apply -f deploy/k8s/credits-deployment.yaml
kubectl apply -f deploy/k8s/rental-deployment.yaml
kubectl get all -n scm-4279
```

### Rolling Update & Pod Replacement
```powershell
# PowerShell
kubectl rollout restart deployment/rental-service-4279 -n scm-4279
kubectl rollout status deployment/rental-service-4279 -n scm-4279
kubectl get pods -n scm-4279 -o wide

# Replace a single pod directly
$pod = kubectl get pods -n scm-4279 -l app=credits-service-4279 -o jsonpath="{.items[0].metadata.name}"
kubectl delete pod $pod -n scm-4279
kubectl rollout status deployment/credits-service-4279 -n scm-4279
```

```cmd
REM Windows CMD
kubectl rollout restart deployment/rental-service-4279 -n scm-4279
kubectl rollout status deployment/rental-service-4279 -n scm-4279
kubectl get pods -n scm-4279 -o wide
```

### Port-Forwarding (Keep SOAP & gRPC Internal)
```powershell
# Expose Service A locally (REST, Swagger, SOAP 1.1, WebSocket)
kubectl port-forward -n scm-4279 svc/rental-service-4279 8080:8080

# Optional: inspect internal Service B gRPC port locally
kubectl port-forward -n scm-4279 svc/credits-service-4279 50051:50051
```

```cmd
kubectl port-forward -n scm-4279 svc/rental-service-4279 8080:8080
kubectl port-forward -n scm-4279 svc/credits-service-4279 50051:50051
```

## 9. Automation Scripts & Edge Headless Screenshots

### Full Build-Test-Deploy Pipeline
```powershell
pwsh -File scripts/build-test-deploy.ps1
# Or with Windows PowerShell 5.1:
powershell -ExecutionPolicy Bypass -File scripts/build-test-deploy.ps1
# Skip Docker/K8s locally when only testing .NET:
powershell -ExecutionPolicy Bypass -File scripts/build-test-deploy.ps1 -SkipDocker
```

### Evidence & Microsoft Edge Screenshots
`scripts/capture-evidence.ps1` generates labelled logs and real browser screenshots using Microsoft Edge headless (`Save-EdgeScreenshot`, no Chrome required). Unreachable URLs are skipped with a warning rather than producing fake images.

```powershell
# Default (tests + live REST/SOAP/JWT checks if running + K8s + Edge screenshots of Swagger/WSDL)
powershell -ExecutionPolicy Bypass -File scripts/capture-evidence.ps1

# Capture custom public/local URLs (e.g. Swagger, WSDL, repo page)
powershell -ExecutionPolicy Bypass -File scripts/capture-evidence.ps1 -Browser edge -Urls @(
  "http://localhost:8080/swagger/index.html",
  "http://localhost:8080/soap/rental-availability?wsdl"
)
```

Direct Edge headless screenshot command (PowerShell):
```powershell
& "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe" `
  --headless --disable-gpu --window-size=1280,800 `
  --user-data-dir="$env:TEMP\scm4279-edge" `
  --screenshot="$PWD\docs\evidence\swagger-ui.png" `
  "http://localhost:8080/swagger/index.html"
```

Direct Edge headless screenshot command (Windows CMD):
```cmd
"%ProgramFiles(x86)%\Microsoft\Edge\Application\msedge.exe" --headless --disable-gpu --window-size=1280,800 --user-data-dir="%TEMP%\scm4279-edge" --screenshot="%CD%\docs\evidence\swagger-ui.png" "http://localhost:8080/swagger/index.html"
```

## 10. External Code Sources & References

All application code, contracts, tests, manifests, and scripts in this repository were written specifically for SCM-4279, using official library APIs and documentation from:
- ASP.NET Core & gRPC for .NET (`Grpc.AspNetCore`, `Grpc.Net.ClientFactory`): https://learn.microsoft.com/aspnet/core/grpc/
- CoreWCF (SOAP 1.1 on .NET 8): https://github.com/CoreWCF/CoreWCF
- Swashbuckle.AspNetCore (OpenAPI / Swagger UI): https://github.com/domaindrivendev/Swashbuckle.AspNetCore
- Microsoft.AspNetCore.Authentication.JwtBearer & `System.IdentityModel.Tokens.Jwt`: https://learn.microsoft.com/aspnet/core/security/authentication/
- xUnit testing framework: https://xunit.net/
