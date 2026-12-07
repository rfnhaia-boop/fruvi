# Guarda as chaves de TESTE do Mercado Pago em credenciais-teste.env (fica fora do git).
# Voce clica em "copiar" no site e aperta Enter aqui. Nao precisa colar.
$arquivo = Join-Path $PSScriptRoot '..\credenciais-teste.env'
$chavePublicaDeProducao = 'APP_USR-e3fbd3b7-0eea-4f4b-8b66-f766a05f7a6a'

function Get-Chave([string]$Titulo, [scriptblock]$Confere) {
  Write-Host ''
  Write-Host $Titulo -ForegroundColor Yellow
  while ($true) {
    $null = Read-Host '  Copiou? Volte aqui e aperte Enter (sem colar)' -AsSecureString
    $valor = "$(Get-Clipboard -Raw)".Trim()
    $erro = & $Confere $valor
    if (-not $erro) { Write-Host '  Peguei.' -ForegroundColor Green; return $valor }
    Write-Host "  $erro" -ForegroundColor Red
  }
}

$publica = Get-Chave '1 de 2: PUBLIC KEY de TESTE' {
  param($v)
  if ($v -eq $chavePublicaDeProducao) { return 'Essa e a de PRODUCAO. Va em Teste e copie de novo.' }
  if ($v -cnotmatch '^(APP_USR|TEST)-[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$') { return 'Isso nao e a Public Key. Copie de novo.' }
}

$token = Get-Chave '2 de 2: ACCESS TOKEN de TESTE' {
  param($v)
  if ($v -cnotmatch '^(APP_USR|TEST)-\d{6,}-[A-Za-z0-9_-]+$') { return 'Isso nao e o Access Token. Copie de novo.' }
  if ($v.StartsWith('TEST-')) { return }
  try { $conta = Invoke-RestMethod 'https://api.mercadopago.com/users/me' -Headers @{ Authorization = "Bearer $v" } }
  catch { return 'O Mercado Pago recusou essa chave. Copie de novo.' }
  if ($conta.tags -notcontains 'test_user') { return 'Essa chave mexe com dinheiro de verdade. Copie a de TESTE.' }
}

$linhas = @()
if (Test-Path $arquivo) { $linhas = @(Get-Content $arquivo | Where-Object { $_ -notmatch '^MercadoPago__(AccessToken|PublicKey)=' }) }
$linhas += "MercadoPago__PublicKey=$publica"
$linhas += "MercadoPago__AccessToken=$token"
Set-Content -Path $arquivo -Value $linhas
Set-Clipboard -Value ' '
Write-Host ''
Write-Host 'Pronto: chaves de teste guardadas.' -ForegroundColor Green
