param(
    [string]$Configuration = "Release",
    [string]$Namespace = "scm-4279",
    [string]$KindCluster = "",
    [switch]$SkipDeploy,
    [switch]$SkipDocker
)

$ErrorActionPreference = "Stop"

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$EvidenceDir = Join-Path $RepoRoot "docs\evidence"
$LogFile = Join-Path $EvidenceDir "pipeline-run.log"
New-Item -ItemType Directory -Force -Path $EvidenceDir | Out-Null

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
    throw ".NET 8 SDK not found on PATH or at '$userDotNet'. Install .NET 8 SDK before running."
}

function Invoke-Step {
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][scriptblock]$Action
    )
    Write-Host ""
    Write-Host "=== [$((Get-Date).ToString('u'))] STEP: $Name ===" -ForegroundColor Cyan
    & $Action
    if ($LASTEXITCODE -ne 0) {
        throw "Step '$Name' failed with exit code $LASTEXITCODE."
    }
}

Start-Transcript -Path $LogFile -Force | Out-Null
Push-Location $RepoRoot

try {
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
    $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = "1"
    $env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = "0"
    $env:DOTNET_NOLOGO = "1"

    $dotnet = Resolve-DotNetPath
    Write-Host "Using dotnet: $dotnet"
    Write-Host "SDK Version: $(& $dotnet --version)"
    Write-Host "Repo Root:   $RepoRoot"

    $Solution = Join-Path $RepoRoot "SCM-4279.sln"
    $CreditsImage = "credits-service-4279:1.0"
    $RentalImage = "rental-service-4279:1.0"

    Invoke-Step "Restore NuGet packages" {
        & $dotnet restore $Solution
    }

    Invoke-Step "Build solution ($Configuration)" {
        & $dotnet build $Solution -c $Configuration --no-restore
    }

    Invoke-Step "Run unit & integration tests (stop on failure)" {
        $testLog = Join-Path $EvidenceDir "01-dotnet-tests.log"
        & $dotnet test $Solution -c $Configuration --no-build --verbosity normal 2>&1 |
            Tee-Object -FilePath $testLog
        if ($LASTEXITCODE -ne 0) {
            throw "Tests failed. See $testLog"
        }
    }

    if ($SkipDocker) {
        Write-Host "Skipping Docker build/load/deploy (-SkipDocker specified)." -ForegroundColor Yellow
        return
    }

    if (-not (Get-Command docker -ErrorAction SilentlyContinue)) {
        Write-Warning "Docker CLI not found. Skipping image build and Kubernetes deployment."
        return
    }

    Invoke-Step "Build Credits Service image ($CreditsImage)" {
        docker build -f "deploy/docker/Dockerfile.credits" -t $CreditsImage .
    }

    Invoke-Step "Build Rental Service image ($RentalImage)" {
        docker build -f "deploy/docker/Dockerfile.rental" -t $RentalImage .
    }

    if ($SkipDeploy) {
        Write-Host "Skipping Kubernetes deploy (-SkipDeploy specified)." -ForegroundColor Yellow
        return
    }

    if (Get-Command kind -ErrorAction SilentlyContinue) {
        Invoke-Step "Load images into kind" {
            if ([string]::IsNullOrWhiteSpace($KindCluster)) {
                kind load docker-image $CreditsImage
                if ($LASTEXITCODE -ne 0) { throw "kind load failed for $CreditsImage" }
                kind load docker-image $RentalImage
            } else {
                kind load docker-image $CreditsImage --name $KindCluster
                if ($LASTEXITCODE -ne 0) { throw "kind load failed for $CreditsImage" }
                kind load docker-image $RentalImage --name $KindCluster
            }
        }
    } else {
        Write-Warning "kind CLI not found; assuming local Docker image daemon is accessible to cluster."
    }

    if (-not (Get-Command kubectl -ErrorAction SilentlyContinue)) {
        Write-Warning "kubectl not found. Skipping Kubernetes manifest apply."
        return
    }

    Invoke-Step "Apply Kubernetes manifests in namespace '$Namespace'" {
        kubectl apply -f "deploy/k8s/namespace.yaml"
        if ($LASTEXITCODE -ne 0) { throw "Failed to apply namespace.yaml" }

        $secretCheck = kubectl get secret scm-4279-secrets -n $Namespace --ignore-not-found
        if (-not $secretCheck) {
            Write-Warning "Secret 'scm-4279-secrets' does not exist in namespace '$Namespace'. Create it from deploy/k8s/secret.yaml.example or 'kubectl create secret generic scm-4279-secrets -n $Namespace --from-literal=JWT_SIGNING_KEY=... --from-literal=JWT_ISSUER=scm-4279-issuer --from-literal=JWT_AUDIENCE=scm-4279-api' so rental-service-4279 can start."
        }

        kubectl apply -f "deploy/k8s/credits-deployment.yaml"
        if ($LASTEXITCODE -ne 0) { throw "Failed to apply credits-deployment.yaml" }
        kubectl apply -f "deploy/k8s/rental-deployment.yaml"
        if ($LASTEXITCODE -ne 0) { throw "Failed to apply rental-deployment.yaml" }

        kubectl rollout status deployment/credits-service-4279 -n $Namespace --timeout=120s
        if ($LASTEXITCODE -ne 0) { throw "Rollout failed for credits-service-4279" }
        kubectl rollout status deployment/rental-service-4279 -n $Namespace --timeout=120s
        if ($LASTEXITCODE -ne 0) { throw "Rollout failed for rental-service-4279" }

        $k8sLog = Join-Path $EvidenceDir "04-k8s-deployment.log"
        kubectl get all -n $Namespace 2>&1 | Tee-Object -FilePath $k8sLog
        if ($LASTEXITCODE -ne 0) { throw "kubectl get all failed in namespace '$Namespace'" }
    }

    Write-Host ""
    Write-Host "Pipeline completed successfully! Log saved to $LogFile" -ForegroundColor Green
}
finally {
    Pop-Location
    Stop-Transcript | Out-Null
}
