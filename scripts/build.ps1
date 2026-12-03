$root = Split-Path -Parent $PSScriptRoot
$tpl = [System.IO.File]::ReadAllText("$root\src\fruvi-os-template.html", [System.Text.Encoding]::UTF8)
$imgJson = [System.IO.File]::ReadAllText("$root\assets\images.json", [System.Text.Encoding]::UTF8)
$out = $tpl.Replace('__EMBEDDED_IMAGES_JSON__', $imgJson)
[System.IO.File]::WriteAllText("$root\index.html", $out, [System.Text.Encoding]::UTF8)
Write-Host "Build concluído: index.html ($([math]::Round($out.Length / 1024, 1)) KB)"
