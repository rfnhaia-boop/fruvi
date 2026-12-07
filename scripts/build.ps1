$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$tpl = [System.IO.File]::ReadAllText("$root\src\fruvi-os-template.html", [System.Text.Encoding]::UTF8)
$imgJson = [System.IO.File]::ReadAllText("$root\assets\images.json", [System.Text.Encoding]::UTF8)
$out = $tpl.Replace('__EMBEDDED_IMAGES_JSON__', $imgJson)

[System.IO.File]::WriteAllText("$root\index.html", $out, [System.Text.UTF8Encoding]::new($false))

$wwwroot = "$root\backend\src\Fruvi.Api\wwwroot"
New-Item -ItemType Directory -Force -Path $wwwroot | Out-Null
[System.IO.File]::WriteAllText("$wwwroot\index.html", $out, [System.Text.UTF8Encoding]::new($false))

New-Item -ItemType Directory -Force -Path "$wwwroot\avatares" | Out-Null
Copy-Item "$root\assets\avatares\*.webp" "$wwwroot\avatares\" -Force
# o index.html solto na raiz (previa sem servidor) tambem precisa das imagens
New-Item -ItemType Directory -Force -Path "$root\avatares" | Out-Null
Copy-Item "$root\assets\avatares\*.webp" "$root\avatares\" -Force

Write-Host "Build concluído: index.html + wwwroot/index.html ($([math]::Round($out.Length / 1024, 1)) KB)"
