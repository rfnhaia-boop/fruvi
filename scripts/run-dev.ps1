# Sobe a API local carregando as credenciais de teste de .\credenciais-teste.env (os valores nunca sao impressos).
# -Fake: sem credenciais, pagamento simulado (o teste ponta a ponta fica previsivel)
param([int]$Port = 5181, [switch]$Fake)
$root = Split-Path $PSScriptRoot -Parent
$file = Join-Path $root 'credenciais-teste.env'
if (-not $Fake -and (Test-Path $file)) {
  foreach ($line in Get-Content $file) {
    if ($line -match '^\s*([A-Za-z0-9_]+)\s*=\s*(.+?)\s*$') { Set-Item -Path "env:$($Matches[1])" -Value $Matches[2].Trim('"') ; Write-Output "carregado: $($Matches[1])" }
  }
}
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:ASPNETCORE_URLS = "http://localhost:$Port"
Set-Location (Join-Path $root 'backend\src\Fruvi.Api')
dotnet run --no-launch-profile
