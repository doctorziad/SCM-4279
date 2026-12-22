# SCM-4279 — Equipment: Rental / Rental Credits (C# / .NET 8)

**Student ID:** `4278`  
**Assignment Number (`N`):** `4279`  
**Project:** `Equipment: Rental / Rental credits`  
**Repository:** `SCM-4279`  
**Namespace:** `scm-4279`  
**Container Images:** `rental-service-4279:1.0` (Service A), `credits-service-4279:1.0` (Service B)  
**Business Rules:**
- Cost formula: `cost = quantity * days`
- `quantity >= 1`
- `days` must be strictly between `1` and `4` inclusive (`1 <= days <= 4`)
- Duplicate release protection enabled (second release rejected with `AlreadyExists` / HTTP `409` without altering capacity)
- Fail-closed on gRPC error (if gRPC fails or rejects, no transaction is created, updated, or deleted)

## Initial Seed Configuration

Stored in `assignment-config.json`:

| Resource ID | Description | Initial Capacity |
| --- | --- | --- |
| `4279-R1` | Equipment Resource 4279-R1 | `4299` |
| `4279-R2` | Equipment Resource 4279-R2 | `4304` |
| `4279-R3` | Equipment Resource 4279-R3 | `4309` |

## Solution Structure

- `assignment-config.json` — assignment parameters, seed capacities, business rules, and image names.
- `SCM-4279.sln` — .NET 8 solution referencing all services, clients, and tests.
- `protos/credits.proto` — `proto3` contract shared by Service B (server) and Service A (client).
- `docs/openapi.json` — exported OpenAPI 3.0.1 specification for the Service A REST API.
- `docs/rental-availability.wsdl` — SOAP 1.1 WSDL contract for read-only availability queries.
- `src/ServiceB` — ASP.NET Core gRPC server (`CreditsService.csproj`, `Grpc.AspNetCore`, HTTP/2 on port `50051`) owning resource capacities, active reservations, released transaction IDs, and reset (`src/ServiceB/Dockerfile`).
- `src/ServiceA` — ASP.NET Core Web API (`RentalService.csproj`, HTTP/1.1 on port `8080` / `18080` locally, `src/ServiceA/Dockerfile`) exposing:
  - **REST API** (`POST /api/rentals`, `GET /api/rentals/{id}`, `PUT /api/rentals/{id}`, `DELETE /api/rentals/{id}`, `POST /api/admin/reset`, `GET /health`) + OpenAPI/Swagger UI at `/swagger`
  - **SOAP 1.1 API** (`/soap/rental-availability`, live WSDL at `/soap/rental-availability?wsdl`) querying Service B via gRPC (internal, no public Ingress)
  - **WebSocket API** (`/ws/rentals`) for JSON resource subscriptions (`{"action":"subscribe","resourceId":"4279-R1"}`) and live `created` / `updated` / `cancelled` broadcasts
  - **JWT Bearer Security & RBAC** validating signature, `exp`, `iss`, and `aud` on REST requests and WebSocket handshakes (`PUT`, `DELETE`, and `POST /api/admin/reset` restricted to `Admin` role; `403 Forbidden` for valid `User` tokens)
- `k8s/` — Kubernetes manifests for namespace `scm-4279` (`namespace.yaml`, `credits-deployment.yaml`, `rental-deployment.yaml`, and placeholder `secret.yaml.example` — never commit real secrets).
- `Jenkinsfile` & `scripts/` — CI/CD pipeline (`Jenkinsfile`), stop-on-failure build/test/Docker/kind/K8s script (`scripts/build-test-deploy.ps1`), and automated log + Edge headless screenshot script (`scripts/capture-evidence.ps1`).
- `clients/TokenGenerator` — local CLI generating dummy `Admin`, `User`, and expired JWTs with signing key, issuer, and audience supplied strictly via env/args.
- `clients/WsClient` — console WebSocket test client subscribing to resource updates and printing live JSON events.
- `tests/Scm4279.Tests` — xUnit unit and end-to-end integration tests covering CRUD, boundaries, insufficient capacity, duplicate release, fail-closed gRPC (`503`), SOAP valid/WSDL/fault, WebSocket notifications, and JWT `401`/`403`.
- `evidence/` — saved verification logs (`evidence/*.log`), manual checklist (`evidence/MANUAL-SCREENSHOTS-CHECKLIST.md`), and real Microsoft Edge headless captures (`evidence/screenshots/*.png`).

---

## Dependency Versions

- **Runtime / SDK:** `.NET 8.0` (verified with `8.0.428`; container images `mcr.microsoft.com/dotnet/sdk:8.0`, `mcr.microsoft.com/dotnet/aspnet:8.0`)
- **Service B (`src/ServiceB/CreditsService.csproj`):**
  - `Grpc.AspNetCore` `2.67.0`
- **Service A (`src/ServiceA/RentalService.csproj`):**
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
- **TokenGenerator (`clients/TokenGenerator/TokenGenerator.csproj`):**
  - `System.IdentityModel.Tokens.Jwt` `8.19.1`
- **Tests (`tests/Scm4279.Tests/Scm4279.Tests.csproj`):**
  - `Microsoft.NET.Test.Sdk` `17.12.0`
  - `xunit` `2.9.2`
  - `xunit.runner.visualstudio` `2.8.2`
  - `System.IdentityModel.Tokens.Jwt` `8.19.1`

---

## Prerequisites

- **.NET 8 SDK** (if `dotnet` on `PATH` points only to a runtime, use `$env:USERPROFILE\.dotnet\dotnet.exe` in PowerShell or `"%USERPROFILE%\.dotnet\dotnet.exe"` in CMD):
  ```powershell
  $DOTNET = if ((Get-Command dotnet -ErrorAction SilentlyContinue) -and (& dotnet --list-sdks 2>$null)) { "dotnet" } else { "$env:USERPROFILE\.dotnet\dotnet.exe" }
  & $DOTNET --version   # should print 8.0.x
  ```
- **Microsoft Edge** (`msedge.exe`) for headless `.png` screenshot capture (no Chrome required).
- **Docker**, **`kind`**, and **`kubectl`** (required for Task 6 container and cluster steps):
  ```powershell
  docker version
  kind version
  kubectl version --client
  ```

> **Port Note:** On Windows machines where port `8080` is reserved/excluded by Hyper-V, use `18080` for Service A (shown below). Replace `18080` with `8080` if port `8080` is free on your machine.

---

## Security Notice (Zero Hardcoded Secrets)

No signing keys, passwords, or tokens are hardcoded or committed. Runtime configuration is injected strictly via environment variables or the Kubernetes `Secret` (`scm-4279-secrets`):

- `JWT_SIGNING_KEY` (minimum 32 bytes for HS256)
- `JWT_ISSUER` (e.g., `scm-4279-issuer`)
- `JWT_AUDIENCE` (e.g., `scm-4279-api`)
- `CREDITS_GRPC_URL` (e.g., `http://localhost:50051` locally, `http://credits-service-4279:50051` in Kubernetes)

Role-based access control:
- `POST /api/rentals`, `GET /api/rentals/{id}`, `WS /ws/rentals`: valid `User` or `Admin` JWT
- `PUT /api/rentals/{id}`, `DELETE /api/rentals/{id}`, `POST /api/admin/reset`: `Admin` role only (`403 Forbidden` for `User`)
- Missing / invalid / expired JWT: `401 Unauthorized` on REST and handshake rejection on WebSocket
- SOAP (`/soap/rental-availability`) and gRPC (`50051`) remain internal only (no public Ingress).

---

## Step-by-Step Guide to Try Each Task

### Setup — Build & Generate Runtime Signing Key / Dummy JWTs

#### PowerShell
```powershell
$DOTNET = if ((Get-Command dotnet -ErrorAction SilentlyContinue) -and (& dotnet --list-sdks 2>$null)) { "dotnet" } else { "$env:USERPROFILE\.dotnet\dotnet.exe" }
& $DOTNET restore SCM-4279.sln
& $DOTNET build SCM-4279.sln -c Release --no-restore

# Generate a random 32-byte signing key in memory (never commit it)
$bytes = New-Object byte[] 32
[System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
$env:JWT_SIGNING_KEY = [Convert]::ToBase64String($bytes)
$env:JWT_ISSUER      = "scm-4279-issuer"
$env:JWT_AUDIENCE    = "scm-4279-api"

# Generate dummy Admin, User, and expired tokens
$ADMIN_TOKEN   = (& $DOTNET run --no-build -c Release --project clients/TokenGenerator -- --role Admin --raw | Out-String).Trim()
$USER_TOKEN    = (& $DOTNET run --no-build -c Release --project clients/TokenGenerator -- --role User --raw | Out-String).Trim()
$EXPIRED_TOKEN = (& $DOTNET run --no-build -c Release --project clients/TokenGenerator -- --role User --expires-minutes -5 --raw | Out-String).Trim()
```

#### Windows CMD
```cmd
set DOTNET=%USERPROFILE%\.dotnet\dotnet.exe
"%DOTNET%" restore SCM-4279.sln
"%DOTNET%" build SCM-4279.sln -c Release --no-restore

set JWT_SIGNING_KEY=<paste-a-random-32+-byte-key-here>
set JWT_ISSUER=scm-4279-issuer
set JWT_AUDIENCE=scm-4279-api
"%DOTNET%" run --no-build -c Release --project clients/TokenGenerator -- --role Admin
"%DOTNET%" run --no-build -c Release --project clients/TokenGenerator -- --role User
```

---

### Task 1 & Task 2 — gRPC Credits Service (Service B) & REST Rental Service (Service A)

1. **Terminal 1 — Start Service B (gRPC HTTP/2 on port `50051`):**

   **PowerShell:**
   ```powershell
   $env:GRPC_PORT = "50051"
   Remove-Item Env:ASPNETCORE_URLS -ErrorAction SilentlyContinue
   & $DOTNET run --no-build -c Release --project src/ServiceB
   ```

   **Windows CMD:**
   ```cmd
   set GRPC_PORT=50051
   set ASPNETCORE_URLS=
   "%DOTNET%" run --no-build -c Release --project src/ServiceB
   ```

2. **Terminal 2 — Start Service A (REST, SOAP 1.1, WebSocket, Swagger on port `18080`):**

   **PowerShell:**
   ```powershell
   $env:ASPNETCORE_URLS  = "http://localhost:18080"
   $env:CREDITS_GRPC_URL = "http://localhost:50051"
   $env:JWT_SIGNING_KEY  = "<same-value-as-your-token-terminal>"
   $env:JWT_ISSUER       = "scm-4279-issuer"
   $env:JWT_AUDIENCE     = "scm-4279-api"
   & $DOTNET run --no-build -c Release --project src/ServiceA
   ```

   **Windows CMD:**
   ```cmd
   set ASPNETCORE_URLS=http://localhost:18080
   set CREDITS_GRPC_URL=http://localhost:50051
   set JWT_SIGNING_KEY=<same-value-as-your-token-terminal>
   set JWT_ISSUER=scm-4279-issuer
   set JWT_AUDIENCE=scm-4279-api
   "%DOTNET%" run --no-build -c Release --project src/ServiceA
   ```

3. **Verify health & open Swagger UI:**
   - Health check: `Invoke-RestMethod -Uri "http://localhost:18080/health"` → `{"status":"ok","service":"rental-service-4279","assignment":4279}`
   - Swagger UI: `http://localhost:18080/swagger/index.html` (live OpenAPI JSON: `http://localhost:18080/swagger/v1/swagger.json`, saved snapshot: `docs/openapi.json`)
   - Click **Authorize**, paste `$USER_TOKEN` or `$ADMIN_TOKEN` (without the `Bearer ` prefix), and use **Try it out**.

4. **Terminal 3 — Try full REST CRUD, delta, boundaries & duplicate release:**
   ```powershell
   $base = "http://localhost:18080"

   # Create (User or Admin) — cost = 3 * 2 = 6, remaining = 4293 (HTTP 201)
   $created = Invoke-RestMethod -Uri "$base/api/rentals" -Method Post `
     -ContentType "application/json" `
     -Headers @{ Authorization = "Bearer $USER_TOKEN" } `
     -Body '{"resourceId":"4279-R1","quantity":3,"days":2,"customerName":"Demo Crew"}'
   $created
   $txId = $created.transactionId

   # Read (User or Admin) — HTTP 200
   Invoke-RestMethod -Uri "$base/api/rentals/$txId" -Method Get `
     -Headers @{ Authorization = "Bearer $USER_TOKEN" }

   # Update (Admin only) — newCost = 5 * 3 = 15, delta = +9, remaining = 4284 (HTTP 200)
   Invoke-RestMethod -Uri "$base/api/rentals/$txId" -Method Put `
     -ContentType "application/json" `
     -Headers @{ Authorization = "Bearer $ADMIN_TOKEN" } `
     -Body '{"quantity":5,"days":3,"customerName":"Demo Crew Updated"}'

   # Cancel / Delete (Admin only) — releases 15, remaining = 4299 (HTTP 200)
   Invoke-RestMethod -Uri "$base/api/rentals/$txId" -Method Delete `
     -Headers @{ Authorization = "Bearer $ADMIN_TOKEN" }

   # Duplicate Delete (Admin only) — expect HTTP 409 Conflict
   try {
     Invoke-WebRequest -Uri "$base/api/rentals/$txId" -Method Delete `
       -Headers @{ Authorization = "Bearer $ADMIN_TOKEN" } -UseBasicParsing
   } catch { "Duplicate DELETE status: $([int]$_.Exception.Response.StatusCode)" }

   # Invalid business rule (days = 5) — expect HTTP 400 Bad Request
   try {
     Invoke-WebRequest -Uri "$base/api/rentals" -Method Post -ContentType "application/json" `
       -Headers @{ Authorization = "Bearer $USER_TOKEN" } `
       -Body '{"resourceId":"4279-R1","quantity":1,"days":5}' -UseBasicParsing
   } catch { "Invalid days=5 status: $([int]$_.Exception.Response.StatusCode)" }

   # Insufficient capacity — expect HTTP 409 Conflict
   try {
     Invoke-WebRequest -Uri "$base/api/rentals" -Method Post -ContentType "application/json" `
       -Headers @{ Authorization = "Bearer $USER_TOKEN" } `
       -Body '{"resourceId":"4279-R1","quantity":2000,"days":3}' -UseBasicParsing
   } catch { "Insufficient capacity status: $([int]$_.Exception.Response.StatusCode)" }

   # Reset both stores to seed capacities (Admin only) — HTTP 200
   Invoke-RestMethod -Uri "$base/api/admin/reset" -Method Post `
     -Headers @{ Authorization = "Bearer $ADMIN_TOKEN" }
   ```

5. **Try fail-closed gRPC (`503 Service Unavailable`) & Service B unit tests:**
   Stop **Terminal 1 (Service B)** and re-run `POST /api/rentals` — Service A returns `HTTP 503` without storing any transaction. Or run the automated tests:
   ```powershell
   & $DOTNET test SCM-4279.sln -c Release --no-build --filter "FullyQualifiedName~CreditsStoreTests" --verbosity normal
   & $DOTNET test SCM-4279.sln -c Release --no-build --filter "FullyQualifiedName~FailClosed_WhenGrpcUnavailable" --verbosity normal
   ```

---

### Task 3 — SOAP 1.1 Read-Only Availability & Faults

Static WSDL contract: `docs/rental-availability.wsdl`  
Live WSDL endpoint: `http://localhost:18080/soap/rental-availability?wsdl`

1. **Valid SOAP 1.1 request (PowerShell):**
   ```powershell
   $soapValid = @'
   <?xml version="1.0" encoding="utf-8"?>
   <soapenv:Envelope xmlns:soapenv="http://schemas.xmlsoap.org/soap/envelope/" xmlns:tns="http://scm-4279.local/soap/rental-availability">
     <soapenv:Header/>
     <soapenv:Body>
       <tns:GetResourceAvailability>
         <tns:resourceId>4279-R1</tns:resourceId>
       </tns:GetResourceAvailability>
     </soapenv:Body>
   </soapenv:Envelope>
   '@

   $resp = Invoke-WebRequest -Uri "http://localhost:18080/soap/rental-availability" `
     -Method Post -ContentType "text/xml; charset=utf-8" `
     -Headers @{ SOAPAction = '"http://scm-4279.local/soap/rental-availability/IRentalAvailabilitySoapService/GetResourceAvailability"' } `
     -Body $soapValid -UseBasicParsing
   $resp.StatusCode   # 200
   $resp.Content      # Reflects TotalCapacity, ReservedCredits, RemainingCapacity, Available
   ```

2. **Invalid resource ID — SOAP 1.1 Fault (`HTTP 500`):**

   **PowerShell:**
   ```powershell
   $soapFault = $soapValid.Replace("4279-R1", "4279-INVALID")
   try {
     Invoke-WebRequest -Uri "http://localhost:18080/soap/rental-availability" `
       -Method Post -ContentType "text/xml; charset=utf-8" `
       -Headers @{ SOAPAction = '"http://scm-4279.local/soap/rental-availability/IRentalAvailabilitySoapService/GetResourceAvailability"' } `
       -Body $soapFault -UseBasicParsing
   } catch {
     "SOAP Fault HTTP: $([int]$_.Exception.Response.StatusCode)"
     $_.ErrorDetails.Message
   }
   ```

   **Windows CMD (raw XML `<s:Fault>`):**
   ```cmd
   curl.exe -i -X POST http://localhost:18080/soap/rental-availability -H "Content-Type: text/xml; charset=utf-8" -H "SOAPAction: \"http://scm-4279.local/soap/rental-availability/IRentalAvailabilitySoapService/GetResourceAvailability\"" -d "<soapenv:Envelope xmlns:soapenv=\"http://schemas.xmlsoap.org/soap/envelope/\" xmlns:tns=\"http://scm-4279.local/soap/rental-availability\"><soapenv:Body><tns:GetResourceAvailability><tns:resourceId>4279-INVALID</tns:resourceId></tns:GetResourceAvailability></soapenv:Body></soapenv:Envelope>"
   ```

3. **Run Task 3 tests:**
   ```powershell
   & $DOTNET test SCM-4279.sln -c Release --no-build --filter "FullyQualifiedName~Soap11_" --verbosity normal
   ```

---

### Task 4 — WebSocket Real-Time Updates (`/ws/rentals` + `clients/WsClient`)

1. **Terminal 3 — Start console WebSocket client:**

   **PowerShell:**
   ```powershell
   & $DOTNET run --no-build -c Release --project clients/WsClient -- `
     --url ws://localhost:18080/ws/rentals `
     --resource 4279-R1 `
     --token $USER_TOKEN
   ```

   **Windows CMD:**
   ```cmd
   "%DOTNET%" run --no-build -c Release --project clients/WsClient -- --url ws://localhost:18080/ws/rentals --resource 4279-R1 --token %USER_TOKEN%
   ```

   Expected initial ack:
   ```json
   {"type":"ack","action":"subscribe","resourceId":"4279-R1","remainingCapacity":4299,"message":"Subscribed to updates for '4279-R1'."}
   ```
   Then run `POST`, `PUT`, and `DELETE` on `4279-R1` from Task 2 to observe live JSON events:
   - `{"transactionId":"...","resourceId":"4279-R1","eventType":"created","remainingCapacity":4293}`
   - `{"transactionId":"...","resourceId":"4279-R1","eventType":"updated","remainingCapacity":4284}`
   - `{"transactionId":"...","resourceId":"4279-R1","eventType":"cancelled","remainingCapacity":4299}`

2. **Test rejected handshake (`401`):**
   ```powershell
   & $DOTNET run --no-build -c Release --project clients/WsClient -- `
     --url ws://localhost:18080/ws/rentals `
     --resource 4279-R1 `
     --token "invalid.token.here"
   ```

3. **Run Task 4 tests:**
   ```powershell
   & $DOTNET test SCM-4279.sln -c Release --no-build --filter "FullyQualifiedName~WebSocket_" --verbosity normal
   ```

---

### Task 5 — JWT Authentication & Role-Based Access Control (RBAC)

1. **Run live `401` / `403` / `200` checks (PowerShell):**
   ```powershell
   $base = "http://localhost:18080"

   # Missing token -> 401
   try { Invoke-WebRequest "$base/api/rentals" -Method Post -ContentType "application/json" -Body '{"resourceId":"4279-R1","quantity":1,"days":1}' -UseBasicParsing }
   catch { "Missing JWT: $([int]$_.Exception.Response.StatusCode)" }

   # Invalid token -> 401
   try { Invoke-WebRequest "$base/api/rentals" -Method Post -ContentType "application/json" -Headers @{ Authorization = "Bearer bad.jwt.value" } -Body '{"resourceId":"4279-R1","quantity":1,"days":1}' -UseBasicParsing }
   catch { "Invalid JWT: $([int]$_.Exception.Response.StatusCode)" }

   # Expired token -> 401
   try { Invoke-WebRequest "$base/api/rentals" -Method Post -ContentType "application/json" -Headers @{ Authorization = "Bearer $EXPIRED_TOKEN" } -Body '{"resourceId":"4279-R1","quantity":1,"days":1}' -UseBasicParsing }
   catch { "Expired JWT: $([int]$_.Exception.Response.StatusCode)" }

   # Valid User token calling Admin-only reset -> 403
   try { Invoke-WebRequest "$base/api/admin/reset" -Method Post -Headers @{ Authorization = "Bearer $USER_TOKEN" } -UseBasicParsing }
   catch { "User reset (Admin-only): $([int]$_.Exception.Response.StatusCode)" }

   # Valid Admin token calling reset -> 200
   Invoke-RestMethod "$base/api/admin/reset" -Method Post -Headers @{ Authorization = "Bearer $ADMIN_TOKEN" }
   ```

2. **Run Task 5 tests:**
   ```powershell
   & $DOTNET test SCM-4279.sln -c Release --no-build --filter "FullyQualifiedName~Security_JwtValidation" --verbosity normal
   ```

---

### Task 6 — Containers, Kubernetes (`scm-4279`), and CI/CD

> **Paths Updated:** `src/ServiceA/Dockerfile`, `src/ServiceB/Dockerfile`, `k8s/*.yaml`, `Jenkinsfile`, `scripts/build-test-deploy.ps1`, `scripts/capture-evidence.ps1`, `.gitignore`, `.dockerignore`, and CLI usage messages now all use the current reorganized layout (`src/ServiceA`, `src/ServiceB`, `protos/`, `docs/`, `clients/`, `k8s/`, `evidence/`, and `evidence/screenshots/`).

#### 6a. Build & Load Versioned Docker Images
```powershell
docker build -f src/ServiceB/Dockerfile -t credits-service-4279:1.0 .
docker build -f src/ServiceA/Dockerfile -t rental-service-4279:1.0 .

# If using kind:
kind load docker-image credits-service-4279:1.0
kind load docker-image rental-service-4279:1.0
```

#### 6b. Deploy to Kubernetes (`scm-4279`), Rolling Update & Port-Forwarding
```powershell
kubectl apply -f k8s/namespace.yaml

# Create runtime Secret directly (never commit real keys to Git)
kubectl create secret generic scm-4279-secrets -n scm-4279 `
  --from-literal=JWT_SIGNING_KEY="$env:JWT_SIGNING_KEY" `
  --from-literal=JWT_ISSUER="scm-4279-issuer" `
  --from-literal=JWT_AUDIENCE="scm-4279-api"

# Deploy both services (internal ClusterIP only; no public Ingress for SOAP/gRPC)
kubectl apply -f k8s/credits-deployment.yaml
kubectl apply -f k8s/rental-deployment.yaml
kubectl rollout status deployment/credits-service-4279 -n scm-4279 --timeout=120s
kubectl rollout status deployment/rental-service-4279 -n scm-4279 --timeout=120s
kubectl get all -n scm-4279

# Rolling update & pod replacement verification
kubectl rollout restart deployment/rental-service-4279 -n scm-4279
kubectl rollout status deployment/rental-service-4279 -n scm-4279
kubectl get pods -n scm-4279 -o wide

# Single pod replacement
$pod = kubectl get pods -n scm-4279 -l app=credits-service-4279 -o jsonpath="{.items[0].metadata.name}"
kubectl delete pod $pod -n scm-4279
kubectl rollout status deployment/credits-service-4279 -n scm-4279

# Port-forward Service A locally (SOAP and gRPC remain internal)
kubectl port-forward -n scm-4279 svc/rental-service-4279 18080:8080
# Optional: inspect Service B gRPC locally
kubectl port-forward -n scm-4279 svc/credits-service-4279 50051:50051
```

#### 6c. Automated Build / Test / Deploy Pipeline & Jenkins
```powershell
# PowerShell automation (stops on first failure)
pwsh -File scripts/build-test-deploy.ps1
# Or Windows PowerShell 5.1:
powershell -ExecutionPolicy Bypass -File scripts/build-test-deploy.ps1
# Skip Docker/K8s locally when only verifying .NET:
powershell -ExecutionPolicy Bypass -File scripts/build-test-deploy.ps1 -SkipDocker
```
- **`Jenkinsfile`:** Configure a Windows Jenkins Pipeline job pointing at `Jenkinsfile` (runs restore → build → test gate → Docker build → `kind load` → K8s deploy → evidence capture, and archives `evidence/**` and `**/TestResults/*.trx`).

---

### Task 7 — Executable Tests, Evidence & Edge Headless Screenshots

#### 7a. Run All 24 Automated Tests
```powershell
& $DOTNET test SCM-4279.sln -c Release --no-build --verbosity normal
```
Covers REST CRUD, business-rule boundaries (`quantity >= 1`, `days` in `1..4`), insufficient capacity rollback, `PUT` deltas, duplicate-release rejection (`409`), fail-closed gRPC (`503`), SOAP 1.1 valid/WSDL/fault responses, WebSocket JWT handshake + ack/error + broadcasts, and JWT `401`/`403` RBAC enforcement.

#### 7b. Capture Real Microsoft Edge Headless Screenshots

**PowerShell:**
```powershell
# Scripted evidence capture (logs -> evidence/, PNGs -> evidence/screenshots/; skips unreachable URLs without creating fake images)
powershell -ExecutionPolicy Bypass -File scripts/capture-evidence.ps1 -Browser edge -Urls @(
  "http://localhost:18080/swagger/index.html",
  "http://localhost:18080/soap/rental-availability?wsdl"
)

# Direct Edge headless command
& "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe" `
  --headless=new --disable-gpu --virtual-time-budget=5000 --window-size=1280,900 `
  --user-data-dir="$env:TEMP\scm4279-edge" `
  --screenshot="$PWD\evidence\screenshots\swagger-ui.png" `
  "http://localhost:18080/swagger/index.html"
```

**Windows CMD:**
```cmd
"%ProgramFiles(x86)%\Microsoft\Edge\Application\msedge.exe" --headless=new --disable-gpu --virtual-time-budget=5000 --window-size=1280,900 --user-data-dir="%TEMP%\scm4279-edge" --screenshot="%CD%\evidence\screenshots\swagger-ui.png" "http://localhost:18080/swagger/index.html"
```

#### 7c. Existing Saved Evidence
- `evidence/01-dotnet-tests.log` — `24 / 24` xUnit tests passed
- `evidence/02-rest-soap-ws-demo.log` — Live REST, SOAP, SOAP Fault (`4279-INVALID`), duplicate `DELETE` (`409`), reset (`200`), and `WsClient`
- `evidence/03-security-jwt-checks.log` — Missing/invalid/expired JWT (`401`), `User` (`403`), `Admin` (`200`)
- `evidence/04-k8s-deployment.log` — Kubernetes status note (awaiting Docker/`kind`/`kubectl` host)
- `evidence/pipeline-run.log` — Full PowerShell pipeline transcript
- `evidence/screenshots/05-localhost-18080-swagger-index-html.png` — Edge headless capture of Swagger UI
- `evidence/screenshots/06-localhost-18080-soap-rental-availability-wsdl.png` — Edge headless capture of SOAP 1.1 WSDL
- `evidence/MANUAL-SCREENSHOTS-CHECKLIST.md` — Checklist of remaining manual captures

---

## Sources of External Code

All application code, contracts, tests, manifests, and scripts in this repository were written specifically for SCM-4279, using official library APIs and documentation from:
- ASP.NET Core & gRPC for .NET (`Grpc.AspNetCore`, `Grpc.Net.ClientFactory`): https://learn.microsoft.com/aspnet/core/grpc/
- CoreWCF (SOAP 1.1 on .NET 8): https://github.com/CoreWCF/CoreWCF
- Swashbuckle.AspNetCore (OpenAPI / Swagger UI): https://github.com/domaindrivendev/Swashbuckle.AspNetCore
- Microsoft.AspNetCore.Authentication.JwtBearer & `System.IdentityModel.Tokens.Jwt`: https://learn.microsoft.com/aspnet/core/security/authentication/
- xUnit testing framework: https://xunit.net/
