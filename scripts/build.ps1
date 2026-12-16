$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$tpl = [System.IO.File]::ReadAllText("$root\src\fruvi-os-template.html", [System.Text.Encoding]::UTF8)
$imgJson = [System.IO.File]::ReadAllText("$root\assets\images.json", [System.Text.Encoding]::UTF8)
# Fotos em alta (assets/fotos): arquivos separados, o celular baixa so as que aparecem.
# As chaves que tem foto em arquivo saem do JSON embutido (o index.html fica leve).
$fotosJson = '{}'
if (Test-Path "$root\assets\fotos.json") {
  $fotosJson = [System.IO.File]::ReadAllText("$root\assets\fotos.json", [System.Text.Encoding]::UTF8)
  $fotos = $fotosJson | ConvertFrom-Json
  foreach ($k in $fotos.PSObject.Properties.Name) {
    $imgJson = [regex]::Replace($imgJson, '"' + [regex]::Escape($k) + '":"data:[^"]*",?', '')
  }
  $imgJson = $imgJson.Replace(',}', '}')
}
$out = $tpl.Replace('__EMBEDDED_IMAGES_JSON__', $imgJson).Replace('__FOTOS_JSON__', $fotosJson)

[System.IO.File]::WriteAllText("$root\index.html", $out, [System.Text.UTF8Encoding]::new($false))

$wwwroot = "$root\backend\src\Fruvi.Api\wwwroot"
New-Item -ItemType Directory -Force -Path $wwwroot | Out-Null
[System.IO.File]::WriteAllText("$wwwroot\index.html", $out, [System.Text.UTF8Encoding]::new($false))

if (Test-Path "$root\assets\fotos") {
  foreach ($dest in @("$wwwroot\fotos", "$root\fotos")) {
    if (Test-Path $dest) { Remove-Item "$dest\*.webp" -Force }
    New-Item -ItemType Directory -Force -Path $dest | Out-Null
    Copy-Item "$root\assets\fotos\*.webp" "$dest\" -Force
  }
}

New-Item -ItemType Directory -Force -Path "$wwwroot\avatares" | Out-Null
Copy-Item "$root\assets\avatares\*.webp" "$wwwroot\avatares\" -Force
# o index.html solto na raiz (previa sem servidor) tambem precisa das imagens
New-Item -ItemType Directory -Force -Path "$root\avatares" | Out-Null
Copy-Item "$root\assets\avatares\*.webp" "$root\avatares\" -Force

Write-Host "Build concluído: index.html + wwwroot/index.html ($([math]::Round($out.Length / 1024, 1)) KB)"
