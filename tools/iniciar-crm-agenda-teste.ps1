param([string]$ClinicalRoot = (Join-Path $PSScriptRoot '../../../repos/Clinica'))
$ErrorActionPreference = 'Stop'
$crmRoot = Split-Path -Parent $PSScriptRoot
$ClinicalRoot = (Resolve-Path -LiteralPath $ClinicalRoot).Path
$taskDotnet = Join-Path $env:USERPROFILE '.dotnet/dotnet.exe'
if (-not (Test-Path -LiteralPath $taskDotnet)) { $taskDotnet = (Get-Command dotnet).Source }
if (Get-NetTCPConnection -State Listen -LocalPort 5188,5191 -ErrorAction SilentlyContinue) {
    throw 'As portas 5188 ou 5191 estão ocupadas. Encerre o teste anterior antes de iniciar outro.'
}
$fixtureProject = Join-Path $ClinicalRoot 'tools/Clinica.Crm.BookingDemo/Clinica.Crm.BookingDemo.csproj'
& $taskDotnet build $fixtureProject --nologo -v:q
if ($LASTEXITCODE -ne 0) { throw 'Falha ao compilar a ponte fictícia.' }
& $taskDotnet build (Join-Path $crmRoot 'src/Clinica.Crm/Clinica.Crm.csproj') --nologo -v:q
if ($LASTEXITCODE -ne 0) { throw 'Falha ao compilar o CRM.' }
$fixtureDll = Join-Path $ClinicalRoot 'tools/Clinica.Crm.BookingDemo/bin/Debug/net8.0/Clinica.Crm.BookingDemo.dll'
$demoDirectory = Join-Path $env:TEMP ('crm-agenda-demo-' + [Guid]::NewGuid().ToString('N'))
# This key is a public fixture marker, not a real credential. The fixture only accepts loopback.
$fixtureProcess = Start-Process -FilePath $taskDotnet -ArgumentList @("`"$fixtureDll`"", '--CRM_BOOKING_FIXTURE=true') -WindowStyle Hidden -PassThru
Write-Host 'Teste com pacientes fictícios em http://127.0.0.1:5188. Entre como Ana e use Conversas de exemplo > Assumir > Agendar.'
Write-Host 'IA suspensa, sem envio externo, sem conexão ao banco clínico. Ctrl+C encerra o teste.'
try {
    & $taskDotnet run --no-build --project (Join-Path $crmRoot 'src/Clinica.Crm/Clinica.Crm.csproj') --no-launch-profile `
        --urls http://127.0.0.1:5188 --environment Development --CRM_DEMO=true --CRM_PROFILE=demo `
        --CRM_AI_SUSPENDED=true --CRM_SEND_ENABLED=false --CRM_BOOKING_ENABLED=true --CRM_CLINICAL_DISPATCH_ENABLED=false `
        --CRM_CLINIC_URL=http://127.0.0.1:5191 --CRM_CLINIC_KEY=local-booking-fixture-key-no-real-secrets --CRM_DATA_DIR=$demoDirectory
} finally {
    if (-not $fixtureProcess.HasExited) { Stop-Process -Id $fixtureProcess.Id }
}
