<#
.SYNOPSIS
    Met a jour les 3 services Bioma sur Azure Container Apps sans ouvrir le portail Azure.
    Utilise min-replicas=0 (scale-to-zero = 0 credit Azure consomme au repos).
    Optimise le demarrage a froid de bioma-python (cache CLIP pre-calcule, mode hors-ligne).
#>
param(
    [ValidateRange(0, 5)]
    [int]$MinReplicas = 0
)

$ErrorActionPreference = "Stop"

$ResourceGroup = "rg-bioma"
$RegistryOwner = "ianboultchynski"
$Apps = @(
    @{ Name = "bioma-python"; Cpu = "1.0"; Memory = "2.0Gi"; MaxReplicas = 2 },
    @{ Name = "bioma-api";    Cpu = "0.5"; Memory = "1.0Gi"; MaxReplicas = 2 },
    @{ Name = "bioma-blazor"; Cpu = "0.5"; Memory = "1.0Gi"; MaxReplicas = 2 }
)
$Timestamp = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()

$hasAz = $null -ne (Get-Command az -ErrorAction SilentlyContinue)
$hasDocker = $null -ne (Get-Command docker -ErrorAction SilentlyContinue)

if (-not $hasAz -and -not $hasDocker) {
    Write-Error "Ni Azure CLI ('az') ni Docker ne sont installes sur cette machine."
    exit 1
}

function Invoke-Az {
    param([string[]]$Arguments)

    if ($hasAz) {
        & az @Arguments
    }
    else {
        $azureDir = Join-Path $env:USERPROFILE ".azure"
        if (-not (Test-Path $azureDir)) {
            New-Item -ItemType Directory -Path $azureDir | Out-Null
        }
        & docker run --rm -it -v "${azureDir}:/root/.azure" mcr.microsoft.com/azure-cli az @Arguments
    }

    if ($LASTEXITCODE -ne 0) {
        throw "La commande az a echoue (code $LASTEXITCODE)."
    }
}

Write-Host "Verification de la connexion Azure..." -ForegroundColor Cyan
try {
    if ($hasAz) {
        & az account show --only-show-errors *> $null
    }
    else {
        $azureDir = Join-Path $env:USERPROFILE ".azure"
        if (-not (Test-Path $azureDir)) {
            New-Item -ItemType Directory -Path $azureDir | Out-Null
        }
        & docker run --rm -v "${azureDir}:/root/.azure" mcr.microsoft.com/azure-cli az account show --only-show-errors *> $null
    }
    $isLoggedIn = ($LASTEXITCODE -eq 0)
}
catch {
    $isLoggedIn = $false
}

if (-not $isLoggedIn) {
    Write-Host "Connexion a Azure requise (une seule fois)..." -ForegroundColor Yellow
    Invoke-Az @("login", "--use-device-code")
}

Write-Host "Mode de mise a l'echelle : min-replicas=$MinReplicas (0 = scale-to-zero, 0 credit au repos)" -ForegroundColor Cyan

foreach ($appCfg in $Apps) {
    $app = $appCfg.Name
    $image = "ghcr.io/$RegistryOwner/${app}:latest"
    Write-Host "Mise a jour de $app ($image, $($appCfg.Cpu) vCPU, $($appCfg.Memory), min=$MinReplicas)..." -ForegroundColor Green
    $updateArgs = @(
        "containerapp", "update",
        "--name", $app,
        "--resource-group", $ResourceGroup,
        "--image", $image,
        "--cpu", $appCfg.Cpu,
        "--memory", $appCfg.Memory,
        "--min-replicas", "$MinReplicas",
        "--max-replicas", "$($appCfg.MaxReplicas)",
        "--set-env-vars", "DEPLOY_TS=$Timestamp"
    )
    if ($app -eq "bioma-python") {
        $updateArgs += @("BIOMA_CLIP_LOCAL_ONLY=1", "HF_HUB_OFFLINE=1", "TRANSFORMERS_OFFLINE=1", "BIOMA_EAGER_LOAD=1")
    }
    if ($app -in @("bioma-api", "bioma-blazor")) {
        $updateArgs += @("ConnectionStrings__Postgres=secretref:bioma-postgres", "BIOMA_SIGNING_KEY=secretref:bioma-signing-key")
    }
    Invoke-Az $updateArgs
}

Write-Host ""
Write-Host "Deploiement termine !" -ForegroundColor Green
Write-Host "Frontend Blazor : https://bioma-blazor.gentlebay-5dd53ad7.francecentral.azurecontainerapps.io/health"
Write-Host "Backend C#      : https://bioma-api.gentlebay-5dd53ad7.francecentral.azurecontainerapps.io/health"
Write-Host "Backend Python  : https://bioma-python.gentlebay-5dd53ad7.francecentral.azurecontainerapps.io/health"
