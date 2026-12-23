# Test -> build images -> load into kind -> deploy -> check in the cluster. Stops at the first error.
#   scripts/build-test-deploy.ps1                 everything, from the last commit
#   scripts/build-test-deploy.ps1 -Stage Test     one stage: Test, Build or Deploy (the Jenkinsfile uses these)
#   scripts/build-test-deploy.ps1 -SkipDocker     only the tests
#   scripts/build-test-deploy.ps1 -ProveStop      breaks the business rule in the temporary copy: must stop at the tests
# It works on a clean copy of a Git commit, never on unsaved files. The log is evidence/pipeline-run.log.
param(
    [ValidateSet("All", "Test", "Build", "Deploy")]
    [string]$Stage = "All",
    [string]$Commit = "HEAD",
    [string]$Configuration = "Release",
    [string]$Namespace = "scm-4279",
    [string]$KindCluster = "scm-4279",
    [int]$LocalPort = 18080,
    [switch]$SkipDocker,
    [switch]$ProveStop
)

$ErrorActionPreference = "Stop"
$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$EvidenceDir = Join-Path $RepoRoot "evidence"
$LogFile = Join-Path $EvidenceDir $(if ($ProveStop) { "05-pipeline-stops-on-failure.log" } else { "pipeline-run.log" })
New-Item -ItemType Directory -Force -Path $EvidenceDir | Out-Null

function Resolve-DotNetPath {
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($cmd -and (& $cmd.Source --list-sdks)) { return $cmd.Source }
    if ($env:USERPROFILE) {
        $userDotNet = Join-Path $env:USERPROFILE ".dotnet\dotnet.exe"
        if (Test-Path $userDotNet) { return $userDotNet }
    }
    throw ".NET 8 SDK not found. Install it first."
}

# Runs one external command, writes its output to the log and stops the pipeline if it fails.
function Invoke-Tool {
    param([Parameter(Mandatory)][scriptblock]$Command)
    $previous = $ErrorActionPreference
    $ErrorActionPreference = "Continue" # docker and kind write normal progress to stderr
    & $Command 2>&1 | ForEach-Object { "$_" } | Out-Host
    $code = $LASTEXITCODE
    $ErrorActionPreference = $previous
    if ($code -ne 0) { throw "Command failed with exit code ${code}: $Command" }
}

function Write-Step([string]$Name) {
    $script:CurrentStep = $Name
    Write-Host ""
    Write-Host "=== [$((Get-Date).ToString('u'))] STEP: $Name ==="
}

$CurrentStep = "start"
$WorkDir = Join-Path ([System.IO.Path]::GetTempPath()) ("scm4279-" + [guid]::NewGuid().ToString("N"))
$forward = $null
$failed = $false
Start-Transcript -Path $LogFile -Append:($Stage -in "Build", "Deploy") | Out-Null
Push-Location $RepoRoot
try {
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
    $env:DOTNET_NOLOGO = "1"
    $env:BUILDX_NO_DEFAULT_ATTESTATIONS = "1" # plain images, so kind can load them
    $dotnet = Resolve-DotNetPath
    $sha = (git rev-parse --short=7 $Commit)
    if ($LASTEXITCODE -ne 0) { throw "Unknown commit '$Commit'." }
    $version = "1.0.$(git rev-list --count $Commit)-$sha"
    $creditsImage = "credits-service-4279:$version"
    $rentalImage = "rental-service-4279:$version"
    $context = "kind-$KindCluster"

    Write-Host "Version $version (commit $sha), .NET SDK $(& $dotnet --version)"
    if (git status --porcelain) { Write-Host "Note: files that are not committed are NOT part of this run." }

    Write-Step "Clean copy of commit $sha"
    Invoke-Tool { git clone --quiet --no-checkout $RepoRoot $WorkDir }
    Invoke-Tool { git -C $WorkDir checkout --quiet --detach (git rev-parse $Commit) }
    Set-Location $WorkDir

    if ($Stage -in "All", "Test") {
        if ($ProveStop) {
            Write-Host "PROVE STOP: changing maxDays from 4 to 5 in the temporary copy"
            $configFile = Join-Path $WorkDir "assignment-config.json"
            $changed = (Get-Content $configFile -Raw) -replace '"maxDays": 4', '"maxDays": 5'
            [System.IO.File]::WriteAllText($configFile, $changed)
        }
        Write-Step "Build and test (stop on failure)"
        Invoke-Tool { & $dotnet build SCM-4279.sln -c $Configuration --verbosity quiet }
        Invoke-Tool { & $dotnet test SCM-4279.sln -c $Configuration --no-build --logger "console;verbosity=normal" }
    }

    if (-not $SkipDocker -and $Stage -in "All", "Build") {
        Write-Step "Build images with version tag $version"
        Invoke-Tool { docker build --quiet -f src/ServiceB/Dockerfile -t $creditsImage . }
        Invoke-Tool { docker build --quiet -f src/ServiceA/Dockerfile -t $rentalImage . }
    }

    if (-not $SkipDocker -and $Stage -in "All", "Deploy") {
        Write-Step "Load images into the kind cluster '$KindCluster'"
        if (@(kind get clusters) -notcontains $KindCluster) {
            Invoke-Tool { kind create cluster --name $KindCluster --wait 120s }
        }
        # Docker 29 can break 'kind load docker-image' (kind known issues, #3795): load a one-platform archive instead.
        Invoke-Tool { docker image save --platform linux/amd64 -o images.tar $creditsImage $rentalImage }
        Invoke-Tool { kind load image-archive images.tar --name $KindCluster }

        Write-Step "Deploy to namespace '$Namespace'"
        Invoke-Tool { kubectl --context $context apply -f k8s/namespace.yaml }
        $stored = kubectl --context $context -n $Namespace get secret scm-4279-secrets --ignore-not-found -o "jsonpath={.data.JWT_SIGNING_KEY}"
        if ($stored) {
            $env:JWT_SIGNING_KEY = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($stored))
            Write-Host "Secret scm-4279-secrets already exists, keeping it."
        } else {
            if (-not $env:JWT_SIGNING_KEY) {
                $bytes = New-Object byte[] 32
                [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
                $env:JWT_SIGNING_KEY = [Convert]::ToBase64String($bytes)
            }
            # The key goes through a pipe: it is never printed and never written to a file.
            $secret = @{
                apiVersion = "v1"; kind = "Secret"; type = "Opaque"
                metadata = @{ name = "scm-4279-secrets"; namespace = $Namespace }
                stringData = @{ JWT_SIGNING_KEY = $env:JWT_SIGNING_KEY; JWT_ISSUER = "scm-4279-issuer"; JWT_AUDIENCE = "scm-4279-api" }
            } | ConvertTo-Json
            Invoke-Tool { $secret | kubectl --context $context apply -f - }
        }
        $env:JWT_ISSUER = "scm-4279-issuer"
        $env:JWT_AUDIENCE = "scm-4279-api"

        foreach ($name in "credits", "rental") {
            $manifest = (Get-Content "k8s/$name-deployment.yaml" -Raw) -replace "($name-service-4279):1\.0\b", "`$1:$version"
            Invoke-Tool { $manifest | kubectl --context $context apply -f - }
            Invoke-Tool { kubectl --context $context -n $Namespace rollout status "deployment/$name-service-4279" --timeout=120s }
        }

        Write-Step "Check the running services and save the evidence"
        $forward = Start-Process kubectl -PassThru -ArgumentList "--context $context -n $Namespace port-forward svc/rental-service-4279 ${LocalPort}:8080" `
            -RedirectStandardOutput (Join-Path $WorkDir "forward.log") -RedirectStandardError (Join-Path $WorkDir "forward.err")
        $url = "http://localhost:$LocalPort"
        $up = $false
        foreach ($i in 1..50) {
            try { Invoke-RestMethod "$url/health" -TimeoutSec 2 | Out-Null; $up = $true; break } catch { Start-Sleep -Milliseconds 300 }
        }
        if (-not $up) { throw "The port-forward to $url did not open." }
        & (Join-Path $RepoRoot "scripts/capture-evidence.ps1") -SkipTests -RentalBaseUrl $url -Namespace $Namespace -KubeContext $context `
            -Configuration $Configuration -Urls "$url/swagger/index.html", "$url/soap/rental-availability?wsdl"
    }

    Write-Host ""
    Write-Host "PIPELINE PASSED: $version (stage: $Stage$(if ($SkipDocker) { ', without Docker' }))"
}
catch {
    $failed = $true
    Write-Host ""
    Write-Host "ERROR: $($_.Exception.Message)"
    Write-Host "PIPELINE STOPPED at step '$CurrentStep'. Later steps did not run."
}
finally {
    if ($forward -and -not $forward.HasExited) { $forward.Kill() }
    Pop-Location
    Set-Location $RepoRoot
    Remove-Item $WorkDir -Recurse -Force -ErrorAction SilentlyContinue
    Stop-Transcript | Out-Null
}
if ($failed) { exit 1 }
