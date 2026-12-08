# Roda NO SEU COMPUTADOR. Voce clica em "copiar" na Assinatura secreta e aperta Enter aqui.
# Nao precisa colar nada. A assinatura nao aparece na tela e nao e salva neste computador.
param([string]$Servidor = 'root@72.62.107.199')

Write-Host ''
Write-Host 'ASSINATURA SECRETA (aba Producao)' -ForegroundColor Yellow
while ($true) {
  $null = Read-Host '  Copiou? Volte aqui e aperte Enter (sem colar)' -AsSecureString
  $valor = "$(Get-Clipboard -Raw)".Trim()
  if ($valor -cmatch '^[A-Za-z0-9]{48,128}$') { break }
  Write-Host '  O que foi copiado nao e a assinatura secreta. Copie de novo.' -ForegroundColor Red
}

Write-Host 'Conferindo no servidor...'
$valor | ssh $Servidor 'sh /opt/fruvi/conferir-assinatura.sh'
Set-Clipboard -Value ' '
