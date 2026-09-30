param([int]$Port = 5187)
$ErrorActionPreference = 'Stop'
$base = "http://127.0.0.1:$Port"
$session = Invoke-RestMethod "$base/api/session" -SessionVariable cookies
Invoke-RestMethod "$base/api/login" -Method Post -WebSession $cookies -Headers @{'X-CSRF-TOKEN'=$session.csrf} -ContentType 'application/json' -Body '{"agentId":"ana","password":""}' | Out-Null
$session = Invoke-RestMethod "$base/api/session" -WebSession $cookies
$headers = @{'X-CSRF-TOKEN'=$session.csrf}
$state = Invoke-RestMethod "$base/api/ai" -WebSession $cookies
if (!$state.demo -or $state.config.mode -eq 'observer') { throw 'Esta carga requer a instalação local de teste com a Jade fora do modo observador.' }
$fixture = Get-Content (Join-Path $PSScriptRoot '../docs/jade-base-oficial-20260930.json') -Raw -Encoding UTF8 | ConvertFrom-Json
function Save-Json($route,$data) {
    $body = [Text.Encoding]::UTF8.GetBytes(($data | ConvertTo-Json -Depth 20))
    Invoke-RestMethod "$base/api/$route" -Method Post -WebSession $cookies -Headers $headers -ContentType 'application/json; charset=utf-8' -Body $body
}
function Stable-Id($key) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { ([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes('jade-site-20260930/'+$key)))).Replace('-','').Substring(0,32).ToLowerInvariant() } finally { $sha.Dispose() }
}
foreach ($item in $fixture.knowledge) {
    $id = Stable-Id ('knowledge/'+$item.key)
    $old = $state.knowledge | Where-Object id -eq $id | Select-Object -First 1
    # Never overwrite a later team edit or republish archived material on reruns.
    if ($old) { continue }
    Save-Json 'ai/knowledge' @{id=$id;version=0;title=$item.title;category=$item.category;question=$item.question;answer=$item.answer;status='published';sourceUrl=('https://clinicasemdormacae.com.br/'+$item.page+'/');sourceNote=('Site oficial consultado em '+$fixture.verifiedAt+'. Publicação autorizada para o teste local.')} | Out-Null
}
foreach ($item in $fixture.training) {
    $id = Stable-Id ('training/'+$item.key)
    if ($state.training | Where-Object id -eq $id) { continue }
    $history = @(); if ($item.history) { $history = @($item.history) }
    Save-Json 'ai/training' @{id=$id;version=0;title=$item.title;question=$item.question;exampleAnswer=$item.exampleAnswer;history=$history;expectedHandoff=$item.expectedHandoff;requiredTerms=@($item.requiredTerms);status='published'} | Out-Null
}
foreach ($old in $state.knowledge | Where-Object { $_.title -eq 'TESTE FICTÍCIO - documentos' -and $_.status -eq 'published' }) {
    $old.status = 'archived'; Save-Json 'ai/knowledge' $old | Out-Null
}
# Refund policy questions can be answered from the official source; complaints still escalate.
if ($state.config.provider -eq 'openai' -and $state.config.handoffTopics -contains 'reembolso') {
    $state.config.handoffTopics = @($state.config.handoffTopics | Where-Object { $_ -ne 'reembolso' })
    Save-Json 'ai/config' $state.config | Out-Null
}
Write-Output 'Base oficial e exemplos carregados no teste local. Conteúdos anteriores arquivados não foram restaurados.'
