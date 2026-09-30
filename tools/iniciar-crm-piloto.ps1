$ErrorActionPreference = 'Stop'
$crmRoot = Split-Path -Parent $PSScriptRoot
$crmSecrets = Join-Path $env:USERPROFILE '.codex\secrets'
$crmConfigPath = Join-Path $crmSecrets 'clinica-crm-piloto.env'
foreach ($crmLine in Get-Content -LiteralPath $crmConfigPath) {
    if ($crmLine -match '^([A-Z][A-Z0-9_]*)=(.*)$') {
        [Environment]::SetEnvironmentVariable($Matches[1], $Matches[2], 'Process')
    }
}
$crmAgendaConfig = Join-Path $crmSecrets 'clinica-crm-agenda.env'
if (Test-Path -LiteralPath $crmAgendaConfig) {
    foreach ($crmLine in Get-Content -LiteralPath $crmAgendaConfig) {
        if ($crmLine -match '^(CRM_CLINIC_URL|CRM_CLINIC_KEY)=(.+)$') {
            [Environment]::SetEnvironmentVariable($Matches[1], $Matches[2], 'Process')
        }
    }
}
if ($env:CRM_CLINIC_URL -eq 'http://127.0.0.1:5190' -and $env:CRM_CLINIC_KEY) {
    & (Join-Path $PSScriptRoot 'conectar-agenda-privada.ps1')
}
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:CRM_DEMO = 'false'
$env:CRM_PROFILE = 'pilot'
$env:CRM_INFOBIP_ENV = Join-Path $crmSecrets 'clinica-infobip.env'
$env:CRM_AGENTS_FILE = Join-Path $crmSecrets 'clinica-crm-agents.json'
$env:CRM_WEBHOOK_PORT = '5188'
$env:CRM_SEND_ENABLED = 'true'
$env:CRM_FFMPEG = Join-Path (Split-Path -Parent $crmRoot) 'vendor\ffmpeg-runtime\imageio_ffmpeg\binaries\ffmpeg-win-x86_64-v7.1.exe'
$crmConnection = Join-Path (Split-Path -Parent (Split-Path -Parent $crmRoot)) 'outputs\crm\live-connection.json'
if (-not $env:CRM_PUBLIC_URL -and (Test-Path -LiteralPath $crmConnection)) {
    $env:CRM_PUBLIC_URL = (Get-Content -LiteralPath $crmConnection -Raw | ConvertFrom-Json).url
}
$env:ASPNETCORE_URLS = 'http://127.0.0.1:5187;http://127.0.0.1:5188'
$crmDotnet = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
Set-Location -LiteralPath (Join-Path $crmRoot 'src\Clinica.Crm')
& $crmDotnet (Join-Path $crmRoot 'src\Clinica.Crm\bin\ClinicContext\net8.0\Clinica.Crm.dll')
exit $LASTEXITCODE
