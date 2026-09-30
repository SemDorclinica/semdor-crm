$ErrorActionPreference = 'Stop'
$crmRoot = Split-Path -Parent $PSScriptRoot
$crmDotnet = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
if (-not (Test-Path -LiteralPath $crmDotnet)) { $crmDotnet = (Get-Command dotnet -ErrorAction Stop).Source }
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:CRM_DEMO = 'true'
$env:CRM_PROFILE = 'demo'
$env:CRM_SEND_ENABLED = 'false'
$env:CRM_FFMPEG = Join-Path (Split-Path -Parent $crmRoot) 'vendor\ffmpeg-runtime\imageio_ffmpeg\binaries\ffmpeg-win-x86_64-v7.1.exe'
& $crmDotnet run --project (Join-Path $crmRoot 'src\Clinica.Crm\Clinica.Crm.csproj') --no-launch-profile --urls http://127.0.0.1:5186
exit $LASTEXITCODE
