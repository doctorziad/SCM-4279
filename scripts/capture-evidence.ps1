param(
    [string[]]$Urls = @(
        "http://localhost:8080/swagger/index.html",
        "http://localhost:8080/soap/rental-availability?wsdl"
    ),
    [ValidateSet("edge", "auto")]
    [string]$Browser = "edge",
    [string]$RentalBaseUrl = "http://localhost:8080",
    [string]$Namespace = "scm-4279",
    [string]$Configuration = "Release",
    [string]$KubeContext = "kind-scm-4279",
    [switch]$SkipTests,
    [switch]$SkipBrowser
)

$ErrorActionPreference = "Stop"

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$EvidenceDir = Join-Path $RepoRoot "evidence"
$ScreenshotsDir = Join-Path $EvidenceDir "screenshots"
New-Item -ItemType Directory -Force -Path $EvidenceDir | Out-Null
New-Item -ItemType Directory -Force -Path $ScreenshotsDir | Out-Null

function Resolve-DotNetPath {
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($cmd) {
        $sdks = & $cmd.Source --list-sdks 2>$null
        if ($LASTEXITCODE -eq 0 -and $sdks) {
            return $cmd.Source
        }
    }
    $userDotNet = Join-Path $env:USERPROFILE ".dotnet\dotnet.exe"
    if (Test-Path $userDotNet) {
        return $userDotNet
    }
    return $null
}

function Find-EdgeExecutable {
    $candidates = @(
        "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe",
        "${env:ProgramFiles}\Microsoft\Edge\Application\msedge.exe",
        "$env:LOCALAPPDATA\Microsoft\Edge\Application\msedge.exe"
    )
    foreach ($candidate in $candidates) {
        if (Test-Path $candidate) {
            return $candidate
        }
    }
    $cmd = Get-Command msedge.exe -ErrorAction SilentlyContinue
    if ($cmd) {
        return $cmd.Source
    }
    return $null
}

function Test-UrlReachable {
    param([Parameter(Mandatory)][string]$Url)
    try {
        $resp = Invoke-WebRequest -Uri $Url -Method Get -TimeoutSec 5 -UseBasicParsing -ErrorAction Stop
        return ($resp.StatusCode -ge 200 -and $resp.StatusCode -lt 400)
    }
    catch {
        return $false
    }
}

function Save-EdgeScreenshot {
    param(
        [Parameter(Mandatory)][string]$Url,
        [Parameter(Mandatory)][string]$OutputPath,
        [int]$Width = 1280,
        [int]$Height = 800
    )

    $edge = Find-EdgeExecutable
    if (-not $edge) {
        Write-Warning "Microsoft Edge (msedge.exe) not found. Skipping screenshot for $Url."
        return $false
    }

    if (-not (Test-UrlReachable -Url $Url)) {
        Write-Warning "URL not reachable, skipping screenshot (no fake image generated): $Url"
        return $false
    }

    $tempProfile = Join-Path ([System.IO.Path]::GetTempPath()) ("scm4279-edge-" + [guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Force -Path $tempProfile | Out-Null

    try {
        $argsList = @(
            "--headless=new",
            "--disable-gpu",
            "--no-first-run",
            "--no-default-browser-check",
            "--virtual-time-budget=5000",
            "--window-size=$Width,$Height",
            "--user-data-dir=`"$tempProfile`"",
            "--screenshot=`"$OutputPath`"",
            "`"$Url`""
        )

        Write-Host "Capturing Edge screenshot: $Url -> $OutputPath"
        $proc = Start-Process -FilePath $edge -ArgumentList $argsList -Wait -PassThru -NoNewWindow
        if ($proc.ExitCode -eq 0 -and (Test-Path $OutputPath) -and ((Get-Item $OutputPath).Length -gt 0)) {
            Write-Host "Saved screenshot: $OutputPath ($((Get-Item $OutputPath).Length) bytes)" -ForegroundColor Green
            return $true
        }

        Write-Warning "Edge exited with code $($proc.ExitCode) or empty screenshot for $Url."
        return $false
    }
    finally {
        Remove-Item -Path $tempProfile -Recurse -Force -ErrorAction SilentlyContinue
    }
}

function ConvertTo-SafeFileSlug {
    param([Parameter(Mandatory)][string]$Url)
    $slug = $Url -replace "^https?://", ""
    $slug = $slug -replace "[^a-zA-Z0-9]+", "-"
    $slug = $slug.Trim("-").ToLowerInvariant()
    if ($slug.Length -gt 60) {
        $slug = $slug.Substring(0, 60).TrimEnd("-")
    }
    return $slug
}

Push-Location $RepoRoot
try {
    $timestamp = (Get-Date).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ")

    # 1. Automated .NET tests log
    $testsLog = Join-Path $EvidenceDir "01-dotnet-tests.log"
    if (-not $SkipTests) {
        $dotnet = Resolve-DotNetPath
        if ($dotnet) {
            Write-Host "=== Running dotnet test -> $testsLog ===" -ForegroundColor Cyan
            $prevPref = $ErrorActionPreference
            $ErrorActionPreference = "Continue"
            & $dotnet test (Join-Path $RepoRoot "SCM-4279.sln") -c $Configuration --verbosity normal 2>&1 |
                Out-File -FilePath $testsLog -Encoding utf8
            $testExit = $LASTEXITCODE
            $ErrorActionPreference = $prevPref
            if ($testExit -ne 0) {
                throw "dotnet test failed with exit code $testExit. See $testsLog"
            }
            Write-Host "Tests passed. Saved $testsLog" -ForegroundColor Green
        } else {
            "[$timestamp] BLOCKED: .NET 8 SDK not found. Run scripts/capture-evidence.ps1 after installing .NET 8 SDK." |
                Out-File -FilePath $testsLog -Encoding utf8
            Write-Warning ".NET 8 SDK not found; recorded blocker in $testsLog"
        }
    } else {
        Write-Host "Skipping tests (-SkipTests)." -ForegroundColor Yellow
    }

    # 2. Live REST + SOAP + WS demo log (only if RentalService is reachable)
    $demoLog = Join-Path $EvidenceDir "02-rest-soap-ws-demo.log"
    $healthUrl = "$($RentalBaseUrl.TrimEnd('/'))/health"
    $serviceUp = Test-UrlReachable -Url $healthUrl

    if ($serviceUp) {
        Write-Host "=== Capturing live REST/SOAP demo -> $demoLog ===" -ForegroundColor Cyan
        $demoLines = New-Object System.Collections.Generic.List[string]
        $demoLines.Add("[$timestamp] Live Demo Check against $RentalBaseUrl")
        $demoLines.Add("--- GET /health ---")
        $demoLines.Add((Invoke-RestMethod -Uri $healthUrl -Method Get | ConvertTo-Json -Compress))

        $wsdlUrl = "$($RentalBaseUrl.TrimEnd('/'))/soap/rental-availability?wsdl"
        $demoLines.Add("--- GET /soap/rental-availability?wsdl (first 15 lines) ---")
        $wsdlLines = (Invoke-WebRequest -Uri $wsdlUrl -UseBasicParsing -TimeoutSec 5).Content -split "`n" | Select-Object -First 15
        foreach ($line in $wsdlLines) { $demoLines.Add($line.TrimEnd("`r")) }

        # SOAP read-only check (no secrets required)
        $soapEnvelope = @'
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
        $demoLines.Add("--- SOAP GetResourceAvailability (4279-R1) ---")
        $soapResp = Invoke-WebRequest -Uri "$($RentalBaseUrl.TrimEnd('/'))/soap/rental-availability" `
            -Method Post -ContentType "text/xml; charset=utf-8" `
            -Headers @{ SOAPAction = '"http://scm-4279.local/soap/rental-availability/IRentalAvailabilitySoapService/GetResourceAvailability"' } `
            -Body $soapEnvelope -UseBasicParsing -TimeoutSec 5
        $demoLines.Add("HTTP $($soapResp.StatusCode): $($soapResp.Content)")

        # SOAP Fault check for invalid resource ID
        $soapFaultEnvelope = @'
<?xml version="1.0" encoding="utf-8"?>
<soapenv:Envelope xmlns:soapenv="http://schemas.xmlsoap.org/soap/envelope/" xmlns:tns="http://scm-4279.local/soap/rental-availability">
  <soapenv:Header/>
  <soapenv:Body>
    <tns:GetResourceAvailability>
      <tns:resourceId>4279-INVALID</tns:resourceId>
    </tns:GetResourceAvailability>
  </soapenv:Body>
</soapenv:Envelope>
'@
        $demoLines.Add("--- SOAP Fault Check (4279-INVALID) ---")
        try {
            Invoke-WebRequest -Uri "$($RentalBaseUrl.TrimEnd('/'))/soap/rental-availability" `
                -Method Post -ContentType "text/xml; charset=utf-8" `
                -Headers @{ SOAPAction = '"http://scm-4279.local/soap/rental-availability/IRentalAvailabilitySoapService/GetResourceAvailability"' } `
                -Body $soapFaultEnvelope -UseBasicParsing -TimeoutSec 5 -ErrorAction Stop | Out-Null
            $demoLines.Add("UNEXPECTED: invalid SOAP resource returned 200")
        } catch {
            $faultCode = [int]$_.Exception.Response.StatusCode
            $faultBody = if ($_.ErrorDetails -and $_.ErrorDetails.Message) {
                $_.ErrorDetails.Message
            } else {
                $faultReader = New-Object System.IO.StreamReader($_.Exception.Response.GetResponseStream())
                $text = $faultReader.ReadToEnd()
                $faultReader.Dispose()
                $text
            }
            $demoLines.Add("HTTP ${faultCode}: $faultBody")
        }

        # If caller supplied JWT_SIGNING_KEY in env, also run live REST CRUD & JWT security checks without logging tokens/keys!
        $securityLog = Join-Path $EvidenceDir "03-security-jwt-checks.log"
        $secLines = New-Object System.Collections.Generic.List[string]
        $secLines.Add("[$timestamp] Security & JWT Checks against $RentalBaseUrl (tokens and keys are redacted)")

        # Missing token -> 401
        try {
            Invoke-WebRequest -Uri "$($RentalBaseUrl.TrimEnd('/'))/api/rentals" -Method Post -ContentType "application/json" -Body '{"resourceId":"4279-R1","quantity":1,"days":1}' -UseBasicParsing -TimeoutSec 5 | Out-Null
            $secLines.Add("UNEXPECTED: missing token succeeded")
        } catch {
            $code = [int]$_.Exception.Response.StatusCode
            $secLines.Add("Missing token POST /api/rentals -> HTTP $code (expected 401)")
        }

        # Invalid token -> 401
        try {
            Invoke-WebRequest -Uri "$($RentalBaseUrl.TrimEnd('/'))/api/rentals" -Method Post -ContentType "application/json" -Headers @{ Authorization = "Bearer invalid.jwt.token" } -Body '{"resourceId":"4279-R1","quantity":1,"days":1}' -UseBasicParsing -TimeoutSec 5 | Out-Null
            $secLines.Add("UNEXPECTED: invalid token succeeded")
        } catch {
            $code = [int]$_.Exception.Response.StatusCode
            $secLines.Add("Invalid token POST /api/rentals -> HTTP $code (expected 401)")
        }

        $dotnet = Resolve-DotNetPath
        if ($env:JWT_SIGNING_KEY -and $dotnet) {
            foreach ($client in "TokenGenerator", "WsClient") {
                & $dotnet build "clients/$client" -c $Configuration --verbosity quiet --nologo | Out-Null
                if ($LASTEXITCODE -ne 0) { throw "Build of clients/$client failed." }
            }
            $adminJwt   = ((& $dotnet run --no-build -c $Configuration --project "clients/TokenGenerator" -- --role Admin --raw) | Out-String).Trim()
            if ($LASTEXITCODE -ne 0 -or -not $adminJwt) { throw "Failed to generate Admin JWT via TokenGenerator." }
            $userJwt    = ((& $dotnet run --no-build -c $Configuration --project "clients/TokenGenerator" -- --role User --raw) | Out-String).Trim()
            if ($LASTEXITCODE -ne 0 -or -not $userJwt) { throw "Failed to generate User JWT via TokenGenerator." }
            $expiredJwt = ((& $dotnet run --no-build -c $Configuration --project "clients/TokenGenerator" -- --role User --expires-minutes -5 --raw) | Out-String).Trim()
            if ($LASTEXITCODE -ne 0 -or -not $expiredJwt) { throw "Failed to generate expired JWT via TokenGenerator." }

            # Expired token -> 401
            try {
                Invoke-WebRequest -Uri "$($RentalBaseUrl.TrimEnd('/'))/api/rentals" -Method Post -ContentType "application/json" `
                    -Headers @{ Authorization = "Bearer $expiredJwt" } -Body '{"resourceId":"4279-R1","quantity":1,"days":1}' -UseBasicParsing -TimeoutSec 5 | Out-Null
                $secLines.Add("UNEXPECTED: expired token succeeded")
            } catch {
                $code = [int]$_.Exception.Response.StatusCode
                $secLines.Add("Expired token POST /api/rentals -> HTTP $code (expected 401)")
            }

            # One WebSocket connection stays open while REST creates, updates and cancels a rental: ack + 3 events.
            $wsOut = [System.IO.Path]::GetTempFileName()
            $env:JWT_TOKEN = $userJwt # through the environment, so the token is not on a command line
            $wsUrl = ($RentalBaseUrl.TrimEnd('/') -replace '^http', 'ws') + "/ws/rentals"
            $ws = Start-Process $dotnet -PassThru -RedirectStandardOutput $wsOut -WorkingDirectory $RepoRoot `
                -ArgumentList "run --no-build -c $Configuration --project clients/WsClient -- --url $wsUrl --resource 4279-R1 --max-messages 4 --timeout-seconds 30"
            $env:JWT_TOKEN = $null
            foreach ($i in 1..60) { if ((Get-Content $wsOut -Raw) -match '"type":"ack"') { break }; Start-Sleep -Milliseconds 250 }

            $created = Invoke-RestMethod -Uri "$($RentalBaseUrl.TrimEnd('/'))/api/rentals" -Method Post `
                -ContentType "application/json" -Headers @{ Authorization = "Bearer $userJwt" } `
                -Body '{"resourceId":"4279-R1","quantity":2,"days":2,"customerName":"EvidenceDemo"}'
            $demoLines.Add("--- POST /api/rentals (User JWT, redacted) ---")
            $demoLines.Add(($created | ConvertTo-Json -Compress))
            $secLines.Add("Valid User token POST /api/rentals -> HTTP 201 (expected 201)")

            try {
                Invoke-WebRequest -Uri "$($RentalBaseUrl.TrimEnd('/'))/api/rentals/$($created.transactionId)" -Method Put `
                    -ContentType "application/json" -Headers @{ Authorization = "Bearer $userJwt" } `
                    -Body '{"quantity":3,"days":2}' -UseBasicParsing -TimeoutSec 5 | Out-Null
                $secLines.Add("UNEXPECTED: User PUT succeeded")
            } catch {
                $code = [int]$_.Exception.Response.StatusCode
                $secLines.Add("Valid User token PUT /api/rentals/{id} -> HTTP $code (expected 403)")
            }

            try {
                Invoke-WebRequest -Uri "$($RentalBaseUrl.TrimEnd('/'))/api/admin/reset" -Method Post `
                    -Headers @{ Authorization = "Bearer $userJwt" } -UseBasicParsing -TimeoutSec 5 | Out-Null
                $secLines.Add("UNEXPECTED: User reset succeeded")
            } catch {
                $code = [int]$_.Exception.Response.StatusCode
                $secLines.Add("Valid User token POST /api/admin/reset -> HTTP $code (expected 403)")
            }

            $updated = Invoke-RestMethod -Uri "$($RentalBaseUrl.TrimEnd('/'))/api/rentals/$($created.transactionId)" -Method Put `
                -ContentType "application/json" -Headers @{ Authorization = "Bearer $adminJwt" } `
                -Body '{"quantity":3,"days":2,"customerName":"EvidenceDemo"}'
            $demoLines.Add("--- PUT /api/rentals/{id} (Admin JWT, redacted) ---")
            $demoLines.Add(($updated | ConvertTo-Json -Compress))
            $secLines.Add("Valid Admin token PUT /api/rentals/{id} -> HTTP 200 (expected 200)")

            $deleted = Invoke-RestMethod -Uri "$($RentalBaseUrl.TrimEnd('/'))/api/rentals/$($created.transactionId)" -Method Delete `
                -Headers @{ Authorization = "Bearer $adminJwt" }
            $demoLines.Add("--- DELETE /api/rentals/{id} (Admin JWT, redacted) ---")
            $demoLines.Add(($deleted | ConvertTo-Json -Compress))
            $secLines.Add("Valid Admin token DELETE /api/rentals/{id} -> HTTP 200 (expected 200)")

            # Duplicate release -> 409 Conflict
            try {
                Invoke-WebRequest -Uri "$($RentalBaseUrl.TrimEnd('/'))/api/rentals/$($created.transactionId)" -Method Delete `
                    -Headers @{ Authorization = "Bearer $adminJwt" } -UseBasicParsing -TimeoutSec 5 | Out-Null
                $demoLines.Add("UNEXPECTED: duplicate DELETE succeeded")
            } catch {
                $code = [int]$_.Exception.Response.StatusCode
                $demoLines.Add("--- Duplicate DELETE /api/rentals/{id} -> HTTP $code (expected 409) ---")
            }

            $ws.WaitForExit(15000) | Out-Null
            $wsText = Get-Content $wsOut
            Remove-Item $wsOut -ErrorAction SilentlyContinue
            $demoLines.Add("--- WebSocket console client: one open connection ---")
            foreach ($line in $wsText) { $demoLines.Add($line) }
            foreach ($eventType in "created", "updated", "cancelled") {
                if (-not ($wsText -match "`"eventType`":`"$eventType`"")) { throw "WebSocket event '$eventType' was not received." }
            }

            # Reset store back to clean seed capacities
            $resetResp = Invoke-RestMethod -Uri "$($RentalBaseUrl.TrimEnd('/'))/api/admin/reset" -Method Post `
                -Headers @{ Authorization = "Bearer $adminJwt" }
            $demoLines.Add("--- POST /api/admin/reset (Admin JWT, redacted) ---")
            $demoLines.Add(($resetResp | ConvertTo-Json -Compress))
        } else {
            $secLines.Add("INFO: Set JWT_SIGNING_KEY in env to also execute live User/Admin 201/200/403 checks against $RentalBaseUrl.")
        }

        $demoLines | Out-File -FilePath $demoLog -Encoding utf8
        $secLines | Out-File -FilePath $securityLog -Encoding utf8
        Write-Host "Saved $demoLog and $securityLog" -ForegroundColor Green
    } else {
        "[$timestamp] SKIPPED LIVE DEMO: $healthUrl was not reachable. Start CreditsService + RentalService (or kubectl port-forward) and re-run scripts/capture-evidence.ps1." |
            Out-File -FilePath $demoLog -Encoding utf8
        $securityLog = Join-Path $EvidenceDir "03-security-jwt-checks.log"
        "[$timestamp] SKIPPED LIVE SECURITY CHECKS: $healthUrl was not reachable. Full JWT 401/403 automated assertions are recorded in 01-dotnet-tests.log." |
            Out-File -FilePath $securityLog -Encoding utf8
        Write-Warning "RentalService not reachable at $healthUrl; wrote placeholder notices in 02 & 03 logs (see 01-dotnet-tests.log for automated end-to-end coverage)."
    }

    # 3. Real browser screenshots (Edge headless, never fake PNGs)
    if (-not $SkipBrowser) {
        $index = 5
        foreach ($url in $Urls) {
            if ([string]::IsNullOrWhiteSpace($url)) { continue }
            $slug = ConvertTo-SafeFileSlug -Url $url
            $pngPath = Join-Path $ScreenshotsDir ("{0:D2}-{1}.png" -f $index, $slug)
            $saved = $false
            if ($Browser -eq "edge" -or $Browser -eq "auto") {
                $saved = Save-EdgeScreenshot -Url $url -OutputPath $pngPath
            }
            if ($saved) { $index++ }
        }
    } else {
        Write-Host "Skipping browser screenshots (-SkipBrowser)." -ForegroundColor Yellow
    }

    # 4. Kubernetes: objects, a gRPC outage, pod replacement and a rolling update (last, because it closes the port-forward)
    $k8sLog = Join-Path $EvidenceDir "04-k8s-deployment.log"
    if (Get-Command kubectl -ErrorAction SilentlyContinue) {
        Write-Host "=== Capturing Kubernetes checks -> $k8sLog ===" -ForegroundColor Cyan
        $k8sLines = New-Object System.Collections.Generic.List[string]
        function Invoke-Kubectl {
            $k8sLines.Add("")
            $k8sLines.Add("> kubectl $args")
            $previous = $ErrorActionPreference
            $ErrorActionPreference = "Continue"
            kubectl --context $KubeContext -n $Namespace @args 2>&1 | ForEach-Object { $k8sLines.Add("$_") }
            $code = $LASTEXITCODE
            $ErrorActionPreference = $previous
            if ($code -ne 0) { $k8sLines | Out-File $k8sLog -Encoding utf8; throw "kubectl $args failed. See $k8sLog" }
        }
        function Send-Rental {
            try {
                Invoke-RestMethod -Uri "$($RentalBaseUrl.TrimEnd('/'))/api/rentals" -Method Post -ContentType "application/json" -TimeoutSec 20 `
                    -Headers @{ Authorization = "Bearer $adminJwt" } -Body '{"transactionId":"TX-OUTAGE","resourceId":"4279-R2","quantity":2,"days":2}' | Out-Null
                return 201
            } catch { return [int]$_.Exception.Response.StatusCode }
        }

        $k8sLines.Add("[$timestamp] Kubernetes checks in namespace $Namespace")
        Invoke-Kubectl get all -o wide
        $k8sLines.Add(""); $k8sLines.Add("# The Secret exists; only the sizes are shown")
        Invoke-Kubectl describe secret scm-4279-secrets

        if ($serviceUp -and $adminJwt) {
            $k8sLines.Add(""); $k8sLines.Add("# gRPC failure: stop the credits service. POST must be 503.")
            Invoke-Kubectl scale deployment/credits-service-4279 --replicas=0
            Invoke-Kubectl wait --for=delete pod -l app=credits-service-4279 --timeout=60s
            $down = Send-Rental
            $k8sLines.Add("POST /api/rentals (TX-OUTAGE) -> HTTP $down (expected 503)")
            $k8sLines.Add(""); $k8sLines.Add("# Start it again. The same transaction ID works, so the failed request saved nothing.")
            Invoke-Kubectl scale deployment/credits-service-4279 --replicas=1
            Invoke-Kubectl rollout status deployment/credits-service-4279 --timeout=60s
            Start-Sleep -Seconds 2
            $back = Send-Rental
            $k8sLines.Add("POST /api/rentals (TX-OUTAGE) -> HTTP $back (expected 201)")
            if ($down -ne 503 -or $back -ne 201) { $k8sLines | Out-File $k8sLog -Encoding utf8; throw "gRPC failure check: got $down and $back, expected 503 and 201." }
        }

        $k8sLines.Add(""); $k8sLines.Add("# Pod replacement: delete the pod, Kubernetes creates a new one")
        Invoke-Kubectl delete pod -l app=credits-service-4279
        Invoke-Kubectl rollout status deployment/credits-service-4279 --timeout=60s
        Invoke-Kubectl get pods
        $k8sLines.Add(""); $k8sLines.Add("# Rolling update")
        Invoke-Kubectl rollout restart deployment/rental-service-4279
        Invoke-Kubectl rollout status deployment/rental-service-4279 --timeout=120s
        Invoke-Kubectl rollout history deployment/rental-service-4279
        Invoke-Kubectl get pods -o wide
        $k8sLines | Out-File -FilePath $k8sLog -Encoding utf8
        Write-Host "Saved $k8sLog" -ForegroundColor Green
    } else {
        "[$timestamp] SKIPPED: kubectl CLI is not installed on this machine. Run on a host with Docker/kind/kubectl and re-run scripts/capture-evidence.ps1." |
            Out-File -FilePath $k8sLog -Encoding utf8
        Write-Warning "kubectl not found; recorded notice in $k8sLog"
    }

    Write-Host ""
    Write-Host "Evidence capture complete in: $EvidenceDir" -ForegroundColor Green
}
finally {
    Pop-Location
}
