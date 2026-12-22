// Runs scripts/build-test-deploy.ps1 one stage at a time. A failed stage stops the build.
// The Jenkins computer (Windows) needs: Git, .NET 8 SDK, Docker, kind, kubectl.
pipeline {
    agent any

    options {
        timestamps()
        disableConcurrentBuilds()
    }

    stages {
        stage('Test (stop on failure)') {
            steps { bat 'powershell -NoProfile -ExecutionPolicy Bypass -File scripts/build-test-deploy.ps1 -Stage Test' }
        }
        stage('Build Docker images') {
            steps { bat 'powershell -NoProfile -ExecutionPolicy Bypass -File scripts/build-test-deploy.ps1 -Stage Build' }
        }
        stage('Load into kind, deploy and check') {
            steps { bat 'powershell -NoProfile -ExecutionPolicy Bypass -File scripts/build-test-deploy.ps1 -Stage Deploy' }
        }
    }

    post {
        always { archiveArtifacts artifacts: 'evidence/**', allowEmptyArchive: true }
    }
}
