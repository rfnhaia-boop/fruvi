$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$envFile = Join-Path $root '.env'

function New-Secret([int]$bytes) {
  $b = New-Object byte[] $bytes
  [System.Security.Cryptography.RandomNumberGenerator]::Fill($b)
  return ([Convert]::ToBase64String($b) -replace '[+/=]', '')
}

# Primeira vez: gera .env com segredos aleatórios (nunca commitar este arquivo).
if (-not (Test-Path $envFile)) {
  $tpl = Get-Content (Join-Path $root '.env.example') -Raw
  # Banco antigo (volume já existe) foi criado com a senha padrão antiga: mantém para não perder acesso aos dados.
  $existingVolume = (docker volume ls -q 2>$null) | Where-Object { $_ -match 'fruvi_pgdata$' }
  if ($existingVolume) {
    $tpl = $tpl -replace 'POSTGRES_PASSWORD=.*', 'POSTGRES_PASSWORD=fruvi_dev_2026'
    Write-Host "Volume do banco já existe: mantive a senha antiga do Postgres. Troque-a (ALTER USER) antes de ir para a VPS."
  } else {
    $tpl = $tpl -replace 'POSTGRES_PASSWORD=.*', ("POSTGRES_PASSWORD=" + (New-Secret 24))
  }
  $tpl = $tpl -replace 'JWT_SECRET=.*', ("JWT_SECRET=" + (New-Secret 48))
  $tpl = $tpl -replace 'FRUVI_AGENT_API_KEY=.*', ("FRUVI_AGENT_API_KEY=" + (New-Secret 32))
  [System.IO.File]::WriteAllText($envFile, $tpl, [System.Text.UTF8Encoding]::new($false))
  Write-Host ".env criado com segredos aleatórios em $envFile"
}

& "$root\scripts\build.ps1"
docker compose -f "$root\docker-compose.yml" --env-file $envFile up --build -d
Write-Host ""
Write-Host "Fruvi OS & App: http://localhost:5080"
Write-Host "Healthcheck:    http://localhost:5080/health"
Write-Host "Swagger só com ENABLE_SWAGGER=true no .env"
Write-Host "Se o banco era novo e SEED_ADMIN_PASSWORD estava vazio, veja a senha temporária do admin com:"
Write-Host "  docker logs fruvi-api 2>&1 | Select-String 'senha temporária'"
