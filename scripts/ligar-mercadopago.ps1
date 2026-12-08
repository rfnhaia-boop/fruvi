# Roda NO SEU COMPUTADOR. Voce clica em "copiar" no site do Mercado Pago e aperta Enter aqui.
# Nao precisa colar nada. As chaves nao aparecem na tela e nao sao salvas neste computador.
param(
  [string]$Servidor = 'root@72.62.107.199',
  [string]$Aplicacao = '2822258268292628'
)

function Get-Chave([string]$Titulo, [string]$Passo, [string]$Formato, [string]$Erro) {
  Write-Host ''
  Write-Host $Titulo -ForegroundColor Yellow
  Write-Host "  $Passo"
  while ($true) {
    # entrada escondida: se alguem colar aqui por engano, nao aparece
    $null = Read-Host '  Copiou? Volte aqui e aperte Enter (sem colar)' -AsSecureString
    $valor = "$(Get-Clipboard -Raw)".Trim()
    if ($valor -cmatch $Formato) {
      Write-Host '  Peguei.' -ForegroundColor Green
      return $valor
    }
    Write-Host "  $Erro" -ForegroundColor Red
  }
}

$token = Get-Chave '1 de 2: ACCESS TOKEN' `
  'No site: Credenciais > no Access Token, clique no icone de copiar.' `
  "^APP_USR-$Aplicacao-[A-Za-z0-9_-]+$" `
  'O que foi copiado nao e o Access Token da aplicacao Fruvios. Copie de novo.'

$segredo = Get-Chave '2 de 2: ASSINATURA SECRETA' `
  'No site: Configuracao de webhooks > Configurar > desca ate Assinatura secreta > copiar.' `
  '^[A-Za-z0-9]{48,128}$' `
  'O que foi copiado nao e a assinatura secreta. Copie de novo.'

Write-Host ''
Write-Host 'Enviando para o servidor...'
"$token`n$segredo" | ssh $Servidor 'sh /opt/fruvi/ligar-mercadopago.sh'
Set-Clipboard -Value ' '
