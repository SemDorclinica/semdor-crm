param([int]$Port = 5187)
$ErrorActionPreference = 'Stop'
$crmRoot = Split-Path -Parent $PSScriptRoot
# Teste de IA suspenso por decisão da clínica. Histórico mantido no mesmo banco.
$env:OPENAI_API_KEY = $null
$env:CRM_AI_SUSPENDED = 'true'
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:CRM_DEMO = 'true'
$env:CRM_PROFILE = 'demo'
$env:CRM_SEND_ENABLED = 'false'
$env:CRM_CLINIC_URL = ''
$env:CRM_CLINIC_KEY = ''
$env:CRM_OLLAMA_URL = ''
$env:CRM_AGENTS_FILE = ''
$env:CRM_DATA_DIR = Join-Path $env:LOCALAPPDATA 'Clinica/Crm/luna-test'
$env:CRM_OPENAI_DAILY_REQUEST_LIMIT = '100'
$crmDotnet = Join-Path $env:USERPROFILE '.dotnet/dotnet.exe'
if (-not (Test-Path -LiteralPath $crmDotnet)) { $crmDotnet = (Get-Command dotnet -ErrorAction Stop).Source }
Write-Host "CRM com IA suspensa em http://127.0.0.1:$Port — dados separados, sem envio ao WhatsApp."
try {
    & $crmDotnet run --project (Join-Path $crmRoot 'src/Clinica.Crm/Clinica.Crm.csproj') --no-launch-profile --urls "http://127.0.0.1:$Port"
} finally { $env:OPENAI_API_KEY = $null }
exit $LASTEXITCODE
