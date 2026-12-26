# SCM-4279 — Equipment: Rental / Rental Credits (C# / .NET 8)

**Student ID:** `4278`  
**Assignment Number (`N`):** `4279`  
**Project:** `Equipment: Rental / Rental credits`  
**Repository:** `SCM-4279`  
**Namespace:** `scm-4279`  
**Container Images:** `rental-service-4279` (Service A), `credits-service-4279` (Service B), tagged `1.0.<commits>-<commit>`  
**Business Rules:**
- Cost formula: `cost = quantity * days`
- `quantity >= 1`
- `days` must be strictly between `1` and `4` inclusive (`1 <= days <= 4`)
- Duplicate release protection enabled (second release rejected with `AlreadyExists` / HTTP `409` without altering capacity)
- Fail-closed on gRPC error (if gRPC fails or rejects, no transaction is created or updated). If only the answer of Service B is lost, Service A takes the change back

## Initial Seed Configuration

Stored in `assignment-config.json`. Service B reads the capacities and the business rule limits from this file when it starts, so a change there is enough:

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
- `Jenkinsfile` & `scripts/` — CI/CD pipeline (`Jenkinsfile`), stop-on-failure test/build/deploy script that runs from a Git commit (`scripts/build-test-deploy.ps1`), and automated log + Edge headless screenshot script (`scripts/capture-evidence.ps1`).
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

- **.NET 8 SDK** (this should print `8.0.x`):
  ```powershell
  dotnet --version
  ```
  If this prints an error because the SDK is only in your user folder, run this once in each PowerShell window:
  ```powershell
  $env:Path = "$env:USERPROFILE\.dotnet;$env:Path"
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

The commands build the solution, create a random 32-byte signing key in memory (never commit it), and create an Admin token, a User token and an expired token.

#### PowerShell
```powershell
dotnet restore SCM-4279.sln
dotnet build SCM-4279.sln -c Release --no-restore

$bytes = New-Object byte[] 32
[System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
$env:JWT_SIGNING_KEY = [Convert]::ToBase64String($bytes)
$env:JWT_ISSUER      = "scm-4279-issuer"
$env:JWT_AUDIENCE    = "scm-4279-api"

$ADMIN_TOKEN   = (dotnet run --no-build -c Release --project clients/TokenGenerator -- --role Admin --raw | Out-String).Trim()
$USER_TOKEN    = (dotnet run --no-build -c Release --project clients/TokenGenerator -- --role User --raw | Out-String).Trim()
$EXPIRED_TOKEN = (dotnet run --no-build -c Release --project clients/TokenGenerator -- --role User --expires-minutes -5 --raw | Out-String).Trim()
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
   dotnet run --no-build -c Release --project src/ServiceB
   ```

   **Windows CMD:**
   ```cmd
   set GRPC_PORT=50051
   set ASPNETCORE_URLS=
   "%DOTNET%" run --no-build -c Release --project src/ServiceB
   ```

2. **Terminal 2 — Start Service A (REST, SOAP 1.1, WebSocket, Swagger on port `18080`):**

   **PowerShell:** the first two lines create a random key in `%TEMP%\scm4279-key.txt` (outside the repository) if it does not exist. Terminal 3 reads the same file.
   ```powershell
   $keyFile = "$env:TEMP\scm4279-key.txt"
   if (-not (Test-Path $keyFile)) { $bytes = New-Object byte[] 32; [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes); [Convert]::ToBase64String($bytes) | Set-Content $keyFile }
   $env:ASPNETCORE_URLS  = "http://localhost:18080"
   $env:CREDITS_GRPC_URL = "http://localhost:50051"
   $env:JWT_SIGNING_KEY  = Get-Content $keyFile
   $env:JWT_ISSUER       = "scm-4279-issuer"
   $env:JWT_AUDIENCE     = "scm-4279-api"
   dotnet run --no-build -c Release --project src/ServiceA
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

   The first lines read the key of Terminal 2 and create the tokens. Then the commands run in this order:

   | Step | Role | Expected result |
   | --- | --- | --- |
   | Create | User or Admin | `201`, cost = 3 * 2 = 6, remaining = 4293 |
   | Read | User or Admin | `200` |
   | Update | Admin | `200`, new cost = 5 * 3 = 15, delta = +9, remaining = 4284 |
   | Delete | Admin | `200`, releases 15, remaining = 4299 |
   | Delete again | Admin | `409` |
   | Create with `days` = 5 | User or Admin | `400` |
   | Create with too much quantity | User or Admin | `409` |
   | Reset | Admin | `200` |

   ```powershell
   $env:JWT_SIGNING_KEY = Get-Content "$env:TEMP\scm4279-key.txt"
   $env:JWT_ISSUER      = "scm-4279-issuer"
   $env:JWT_AUDIENCE    = "scm-4279-api"
   $ADMIN_TOKEN   = (dotnet run --no-build -c Release --project clients/TokenGenerator -- --role Admin --raw | Out-String).Trim()
   $USER_TOKEN    = (dotnet run --no-build -c Release --project clients/TokenGenerator -- --role User --raw | Out-String).Trim()
   $EXPIRED_TOKEN = (dotnet run --no-build -c Release --project clients/TokenGenerator -- --role User --expires-minutes -5 --raw | Out-String).Trim()

   $base = "http://localhost:18080"

   $created = Invoke-RestMethod -Uri "$base/api/rentals" -Method Post `
     -ContentType "application/json" `
     -Headers @{ Authorization = "Bearer $USER_TOKEN" } `
     -Body '{"resourceId":"4279-R1","quantity":3,"days":2,"customerName":"Demo Crew"}'
   $created
   $txId = $created.transactionId

   Invoke-RestMethod -Uri "$base/api/rentals/$txId" -Method Get `
     -Headers @{ Authorization = "Bearer $USER_TOKEN" }

   Invoke-RestMethod -Uri "$base/api/rentals/$txId" -Method Put `
     -ContentType "application/json" `
     -Headers @{ Authorization = "Bearer $ADMIN_TOKEN" } `
     -Body '{"quantity":5,"days":3,"customerName":"Demo Crew Updated"}'

   Invoke-RestMethod -Uri "$base/api/rentals/$txId" -Method Delete `
     -Headers @{ Authorization = "Bearer $ADMIN_TOKEN" }

   try {
     Invoke-WebRequest -Uri "$base/api/rentals/$txId" -Method Delete `
       -Headers @{ Authorization = "Bearer $ADMIN_TOKEN" } -UseBasicParsing
   } catch { "Duplicate DELETE status: $([int]$_.Exception.Response.StatusCode)" }

   try {
     Invoke-WebRequest -Uri "$base/api/rentals" -Method Post -ContentType "application/json" `
       -Headers @{ Authorization = "Bearer $USER_TOKEN" } `
       -Body '{"resourceId":"4279-R1","quantity":1,"days":5}' -UseBasicParsing
   } catch { "Invalid days=5 status: $([int]$_.Exception.Response.StatusCode)" }

   try {
     Invoke-WebRequest -Uri "$base/api/rentals" -Method Post -ContentType "application/json" `
       -Headers @{ Authorization = "Bearer $USER_TOKEN" } `
       -Body '{"resourceId":"4279-R1","quantity":2000,"days":3}' -UseBasicParsing
   } catch { "Insufficient capacity status: $([int]$_.Exception.Response.StatusCode)" }

   Invoke-RestMethod -Uri "$base/api/admin/reset" -Method Post `
     -Headers @{ Authorization = "Bearer $ADMIN_TOKEN" }
   ```

5. **Try fail-closed gRPC (`503 Service Unavailable`) & Service B unit tests:**
   Stop **Terminal 1 (Service B)** and re-run `POST /api/rentals` — Service A returns `HTTP 503` without storing any transaction. Or run the automated tests:
   ```powershell
   dotnet test SCM-4279.sln -c Release --no-build --filter "FullyQualifiedName~CreditsStoreTests" --verbosity normal
   dotnet test SCM-4279.sln -c Release --no-build --filter "FullyQualifiedName~FailClosed_WhenGrpcUnavailable" --verbosity normal
   ```

---

### Task 3 — SOAP 1.1 Read-Only Availability & Faults

Static WSDL contract: `docs/rental-availability.wsdl`  
Live WSDL endpoint: `http://localhost:18080/soap/rental-availability?wsdl`

1. **Valid SOAP 1.1 request (PowerShell):** the status is `200`, and the content shows `TotalCapacity`, `ReservedCredits`, `RemainingCapacity` and `Available`.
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
   $resp.StatusCode
   $resp.Content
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
   dotnet test SCM-4279.sln -c Release --no-build --filter "FullyQualifiedName~Soap11_" --verbosity normal
   ```

---

### Task 4 — WebSocket Real-Time Updates (`/ws/rentals` + `clients/WsClient`)

1. **Terminal 3 — Start console WebSocket client:**

   **PowerShell:**
   ```powershell
   dotnet run --no-build -c Release --project clients/WsClient -- `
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
   dotnet run --no-build -c Release --project clients/WsClient -- `
     --url ws://localhost:18080/ws/rentals `
     --resource 4279-R1 `
     --token "invalid.token.here"
   ```

3. **Run Task 4 tests:**
   ```powershell
   dotnet test SCM-4279.sln -c Release --no-build --filter "FullyQualifiedName~WebSocket_" --verbosity normal
   ```

---

### Task 5 — JWT Authentication & Role-Based Access Control (RBAC)

1. **Run live `401` / `403` / `200` checks (PowerShell):** in order, a missing token (`401`), an invalid token (`401`), an expired token (`401`), a User token on the Admin-only reset (`403`), and an Admin token on the reset (`200`).
   ```powershell
   $base = "http://localhost:18080"

   try { Invoke-WebRequest "$base/api/rentals" -Method Post -ContentType "application/json" -Body '{"resourceId":"4279-R1","quantity":1,"days":1}' -UseBasicParsing }
   catch { "Missing JWT: $([int]$_.Exception.Response.StatusCode)" }

   try { Invoke-WebRequest "$base/api/rentals" -Method Post -ContentType "application/json" -Headers @{ Authorization = "Bearer bad.jwt.value" } -Body '{"resourceId":"4279-R1","quantity":1,"days":1}' -UseBasicParsing }
   catch { "Invalid JWT: $([int]$_.Exception.Response.StatusCode)" }

   try { Invoke-WebRequest "$base/api/rentals" -Method Post -ContentType "application/json" -Headers @{ Authorization = "Bearer $EXPIRED_TOKEN" } -Body '{"resourceId":"4279-R1","quantity":1,"days":1}' -UseBasicParsing }
   catch { "Expired JWT: $([int]$_.Exception.Response.StatusCode)" }

   try { Invoke-WebRequest "$base/api/admin/reset" -Method Post -Headers @{ Authorization = "Bearer $USER_TOKEN" } -UseBasicParsing }
   catch { "User reset (Admin-only): $([int]$_.Exception.Response.StatusCode)" }

   Invoke-RestMethod "$base/api/admin/reset" -Method Post -Headers @{ Authorization = "Bearer $ADMIN_TOKEN" }
   ```

2. **Run Task 5 tests:**
   ```powershell
   dotnet test SCM-4279.sln -c Release --no-build --filter "FullyQualifiedName~Security_JwtValidation" --verbosity normal
   ```

---

### Task 6 — Containers, Kubernetes (`scm-4279`), and CI/CD

Install once (then open Docker Desktop and wait until it is running):
```powershell
winget install Docker.DockerDesktop
winget install Kubernetes.kind
winget install Kubernetes.kubectl
```

#### 6a, 6b, 6c. One command, from the last commit
```powershell
powershell -ExecutionPolicy Bypass -File scripts/build-test-deploy.ps1
```
It stops at the first error and does this:
1. Makes a clean copy of the last Git commit. Files that are not committed are not used.
2. Builds and runs all tests.
3. Builds both images with a version tag.
4. Creates the kind cluster `scm-4279` if it does not exist, and loads the images.
5. Creates the namespace and the Secret (random key, never printed or saved in a file), and deploys both services.
6. Checks REST, SOAP, WebSocket and JWT through a port-forward. Then it stops the credits service (503), starts it again (201), replaces a pod and does a rolling update.

The logs are written to `evidence/`.

| Command | What it does |
| --- | --- |
| `scripts/build-test-deploy.ps1 -SkipDocker` | Only the tests |
| `scripts/build-test-deploy.ps1 -ProveStop` | Breaks the business rule in the temporary copy: the pipeline must stop at the tests |
| `kubectl -n scm-4279 get all` | Shows the running objects |
| `kubectl port-forward -n scm-4279 svc/rental-service-4279 18080:8080` | Opens Service A on localhost |
| `kind delete cluster --name scm-4279` | Removes everything |

To make tokens for the cluster by hand, read its key into your terminal first:
```powershell
$k = kubectl -n scm-4279 get secret scm-4279-secrets -o "jsonpath={.data.JWT_SIGNING_KEY}"
$env:JWT_SIGNING_KEY = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($k))
```

**`Jenkinsfile`:** a Windows Pipeline job that runs the same script stage by stage (Test, Build, Deploy) and archives `evidence/`.

---

### Task 7 — Executable Tests, Evidence & Edge Headless Screenshots

#### 7a. Run All 25 Automated Tests
```powershell
dotnet test SCM-4279.sln -c Release --no-build --verbosity normal
```
Covers REST CRUD, business-rule boundaries (`quantity >= 1`, `days` in `1..4`), insufficient capacity rollback, `PUT` deltas, duplicate-release rejection (`409`), fail-closed gRPC (`503`), a lost gRPC answer (credits are given back), SOAP 1.1 valid/WSDL/fault responses, WebSocket JWT handshake + ack/error + broadcasts, and JWT `401`/`403` RBAC enforcement.

#### 7b. Capture Real Microsoft Edge Headless Screenshots

**PowerShell, with the script:** it saves the logs in `evidence/` and the PNG files in `evidence/screenshots/`. It skips a URL that does not answer and does not create a fake image.
```powershell
powershell -ExecutionPolicy Bypass -File scripts/capture-evidence.ps1 -Browser edge -Urls @(
  "http://localhost:18080/swagger/index.html",
  "http://localhost:18080/soap/rental-availability?wsdl"
)
```

**PowerShell, with Edge directly:**
```powershell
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

#### 7c. Saved Evidence
The logs saved now are from 23 December, with Docker and a local `kind` cluster (images `1.0.8-77b01d1`). `scripts/build-test-deploy.ps1` replaces `pipeline-run.log` and logs 02 to 04, `-ProveStop` adds log 05, and log 01 is the output of `dotnet test`.

- `evidence/01-dotnet-tests.log` — Full `dotnet test` output
- `evidence/02-rest-soap-ws-demo.log` — Live REST, SOAP, SOAP Fault (`4279-INVALID`), duplicate `DELETE` (`409`), reset (`200`), and `WsClient` with `created` / `updated` / `cancelled` on one connection
- `evidence/03-security-jwt-checks.log` — Missing/invalid/expired JWT (`401`), `User` (`403`), `Admin` (`200`)
- `evidence/04-k8s-deployment.log` — Running pods and services, credits service outage (`503`, then `201`), pod replacement and rolling update
- `evidence/pipeline-run.log` — Full PowerShell pipeline transcript: `25 / 25` xUnit tests passed, image build, load into `kind`, deploy and checks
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
