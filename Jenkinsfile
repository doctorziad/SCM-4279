pipeline {
    agent any

    environment {
        ASSIGNMENT_N      = '4279'
        K8S_NAMESPACE     = 'scm-4279'
        CREDITS_IMAGE     = 'credits-service-4279:1.0'
        RENTAL_IMAGE      = 'rental-service-4279:1.0'
        DOTNET_CLI_TELEMETRY_OPTOUT = '1'
        DOTNET_NOLOGO     = 'true'
    }

    options {
        timestamps()
        disableConcurrentBuilds()
    }

    stages {
        stage('Restore & Build') {
            steps {
                powershell '''
                    $ErrorActionPreference = "Stop"
                    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
                    $dotnet = if ($cmd -and (& $cmd.Source --list-sdks 2>$null)) { $cmd.Source } else { "$env:USERPROFILE\\.dotnet\\dotnet.exe" }
                    & $dotnet restore SCM-4279.sln
                    if ($LASTEXITCODE -ne 0) { throw "dotnet restore failed" }
                    & $dotnet build SCM-4279.sln -c Release --no-restore
                    if ($LASTEXITCODE -ne 0) { throw "dotnet build failed" }
                '''
            }
        }

        stage('Test (Stop on Failure)') {
            steps {
                powershell '''
                    $ErrorActionPreference = "Stop"
                    New-Item -ItemType Directory -Force -Path "docs/evidence" | Out-Null
                    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
                    $dotnet = if ($cmd -and (& $cmd.Source --list-sdks 2>$null)) { $cmd.Source } else { "$env:USERPROFILE\\.dotnet\\dotnet.exe" }
                    & $dotnet test SCM-4279.sln -c Release --no-build --verbosity normal --logger "trx;LogFileName=scm-4279-tests.trx" 2>&1 |
                        Tee-Object -FilePath "docs/evidence/01-dotnet-tests.log"
                    if ($LASTEXITCODE -ne 0) { throw "dotnet test failed - aborting pipeline before build/deploy." }
                '''
            }
        }

        stage('Build Docker Images') {
            steps {
                powershell '''
                    $ErrorActionPreference = "Stop"
                    docker build -f deploy/docker/Dockerfile.credits -t $env:CREDITS_IMAGE .
                    if ($LASTEXITCODE -ne 0) { throw "Credits Docker build failed" }
                    docker build -f deploy/docker/Dockerfile.rental -t $env:RENTAL_IMAGE .
                    if ($LASTEXITCODE -ne 0) { throw "Rental Docker build failed" }
                '''
            }
        }

        stage('Load Images into kind & Deploy') {
            steps {
                powershell '''
                    $ErrorActionPreference = "Stop"
                    $kind = Get-Command kind -ErrorAction SilentlyContinue
                    if ($kind) {
                        kind load docker-image $env:CREDITS_IMAGE
                        if ($LASTEXITCODE -ne 0) { throw "kind load credits image failed" }
                        kind load docker-image $env:RENTAL_IMAGE
                        if ($LASTEXITCODE -ne 0) { throw "kind load rental image failed" }
                    }
                    kubectl apply -f deploy/k8s/namespace.yaml
                    if ($LASTEXITCODE -ne 0) { throw "namespace apply failed" }
                    $secretExists = kubectl get secret scm-4279-secrets -n $env:K8S_NAMESPACE --ignore-not-found
                    if (-not $secretExists) {
                        throw "Missing Kubernetes Secret 'scm-4279-secrets' in namespace '$($env:K8S_NAMESPACE)'. Create it before deploying."
                    }
                    kubectl apply -f deploy/k8s/credits-deployment.yaml
                    if ($LASTEXITCODE -ne 0) { throw "credits deployment apply failed" }
                    kubectl apply -f deploy/k8s/rental-deployment.yaml
                    if ($LASTEXITCODE -ne 0) { throw "rental deployment apply failed" }
                    kubectl rollout status deployment/credits-service-4279 -n $env:K8S_NAMESPACE --timeout=120s
                    if ($LASTEXITCODE -ne 0) { throw "credits rollout failed" }
                    kubectl rollout status deployment/rental-service-4279 -n $env:K8S_NAMESPACE --timeout=120s
                    if ($LASTEXITCODE -ne 0) { throw "rental rollout failed" }
                    kubectl get all -n $env:K8S_NAMESPACE 2>&1 | Tee-Object -FilePath "docs/evidence/04-k8s-deployment.log"
                    if ($LASTEXITCODE -ne 0) { throw "kubectl get all failed" }
                '''
            }
        }

        stage('Capture Evidence') {
            steps {
                powershell '''
                    $ErrorActionPreference = "Stop"
                    & ./scripts/capture-evidence.ps1 -SkipTests -Browser edge
                '''
            }
        }
    }

    post {
        always {
            archiveArtifacts artifacts: 'docs/evidence/**, **/TestResults/*.trx', allowEmptyArchive: true
        }
        failure {
            echo 'SCM-4279 pipeline FAILED. Inspect console output and docs/evidence/ logs.'
        }
        success {
            echo 'SCM-4279 pipeline SUCCEEDED.'
        }
    }
}
