$ErrorActionPreference = 'Stop'
$crmTunnelHost = 'clinica-admin@177.153.66.251'
$crmListener = Get-NetTCPConnection -State Listen -LocalPort 5190 -ErrorAction SilentlyContinue
if ($crmListener) {
    $crmTunnelProcess = Get-CimInstance Win32_Process -Filter "ProcessId=$($crmListener[0].OwningProcess)"
    if ($crmListener[0].LocalAddress -ne '127.0.0.1' -or $crmTunnelProcess.Name -ne 'ssh.exe' -or $crmTunnelProcess.CommandLine -notlike "*$crmTunnelHost*") {
        throw 'A porta da agenda esta ocupada por outro processo.'
    }
    return
}
$crmSsh = (Get-Command ssh.exe).Source
$crmTunnel = Start-Process -FilePath $crmSsh -WindowStyle Hidden -PassThru -ArgumentList @(
    '-N', '-T', '-o', 'BatchMode=yes', '-o', 'StrictHostKeyChecking=yes',
    '-o', 'ExitOnForwardFailure=yes', '-o', 'ConnectTimeout=12',
    '-o', 'ServerAliveInterval=30', '-o', 'ServerAliveCountMax=3',
    '-L', '127.0.0.1:5190:127.0.0.1:5190', $crmTunnelHost
)
for ($crmTry=0; $crmTry -lt 40; $crmTry++) {
    $crmTunnel.Refresh()
    if ($crmTunnel.HasExited) { throw 'Nao foi possivel abrir a conexao privada da agenda.' }
    if (Get-NetTCPConnection -State Listen -LocalPort 5190 -ErrorAction SilentlyContinue) { return }
    Start-Sleep -Milliseconds 300
}
Stop-Process -Id $crmTunnel.Id -ErrorAction SilentlyContinue
throw 'A conexao privada da agenda nao iniciou a tempo.'
