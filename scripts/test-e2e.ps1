# Este teste zera pedidos e muda configurações: o endereço é obrigatório e nome de parâmetro errado para tudo.
[CmdletBinding()]
param(
  [Parameter(Mandatory)][ValidatePattern('^http://(localhost|127\.0\.0\.1):\d+$')][string]$Base,
  [string]$AdminEmail = 'rafael@fruvi.com.br',
  [string]$AdminPassword = 'fruvi123',
  [string]$AgentKey = 'Fruvi_Agent_Bridge_DevKey_2026_ChangeInProd!'
)
# Teste ponta a ponta da API (segurança + vendas). Cria 1 cliente de teste e apaga os pedidos que criou.
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$passed = 0
$failed = @()

function Assert-Test($name, $cond, $detail) {
  if ($cond) { $script:passed++; Write-Output ("[PASS] {0} - {1}" -f $name, $detail) }
  else { $script:failed += "$name ($detail)"; Write-Output ("[FAIL] {0} - {1}" -f $name, $detail) }
}
function Get-Code($scriptBlock) {
  try { & $scriptBlock | Out-Null; return 200 } catch { if ($_.Exception.Response) { return [int]$_.Exception.Response.StatusCode } return -1 }
}
function J($obj) { $obj | ConvertTo-Json -Depth 8 }
function Api($method, $path, $token, $body) {
  $h = @{}
  if ($token) { $h['Authorization'] = "Bearer $token" }
  for ($try = 0; $try -lt 2; $try++) {
    try {
      if ($null -ne $body) { return Invoke-RestMethod "$Base$path" -Method $method -Headers $h -ContentType 'application/json; charset=utf-8' -Body ([Text.Encoding]::UTF8.GetBytes((J $body))) }
      return Invoke-RestMethod "$Base$path" -Method $method -Headers $h
    } catch {
      # limite de 15 req/min por IP (nao e a trava de conta): espera a janela e tenta de novo
      $isRate = $_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 429 -and ("$($_.ErrorDetails.Message)" -match 'requisi')
      if ($isRate -and $try -eq 0) { Start-Sleep -Seconds 62; continue }
      throw
    }
  }
}
function ApiCode($method, $path, $token, $body) { return Get-Code { Api $method $path $token $body } }

for ($i = 0; $i -lt 40; $i++) { try { $h = Invoke-RestMethod "$Base/health" -TimeoutSec 10; break } catch { Start-Sleep -Milliseconds 500 } }
Assert-Test '01. Health + catalogo' ($h.status -eq 'healthy' -and $h.products -ge 1) "db=$($h.database), produtos=$($h.products)"

$front = Invoke-WebRequest "$Base/" -UseBasicParsing
Assert-Test '02. Headers OWASP' ($front.Headers['X-Content-Type-Options'] -eq 'nosniff' -and $front.Headers['X-Frame-Options'] -eq 'SAMEORIGIN' -and [string]::IsNullOrWhiteSpace($front.Headers['Server'])) "nosniff + frame + server oculto"

# --- Visitante (sem login) nao mexe em nada administrativo ---
$anon = @(
  (ApiCode GET '/api/orders' $null $null),
  (ApiCode POST '/api/products' $null @{ name = 'x'; category = 'frutas'; unit = '1 kg'; cost = 1; markupPct = 1; stock = 1 }),
  (ApiCode POST '/api/admin/reset-operations' $null @{ confirm = 'ZERAR' }),
  (ApiCode GET '/api/auth/users' $null $null),
  (ApiCode GET '/api/security/status' $null $null),
  (ApiCode PUT '/api/auth/providers/google' $null @{ googleClientId = '' }),
  (ApiCode PUT '/api/algorithms/weights' $null @{ quizAffinityWeight = 1 }),
  (ApiCode POST '/api/coupons' $null @{ code = 'HACK90'; type = 'pct'; value = 90; minOrder = 0 }),
  (ApiCode PUT '/api/config' $null @{ standardDeliveryFee = 0 }),
  (ApiCode POST '/api/orders' $null @{ items = @(@{ productId = 'limao'; quantity = 1 }) }),
  (ApiCode GET '/api/profile' $null $null)
)
Assert-Test '03. Visitante bloqueado em rotas protegidas' (@($anon | Where-Object { $_ -ne 401 }).Count -eq 0) ("codigos=" + ($anon -join ','))

$anonBoot = Api GET '/api/state/bootstrap' $null $null
$leakCost = @($anonBoot.products | Where-Object { $null -ne $_.cost }).Count
Assert-Test '04. Bootstrap do visitante sem dados sensiveis' ($anonBoot.viewer -eq 'anonymous' -and @($anonBoot.orders).Count -eq 0 -and @($anonBoot.conversations).Count -eq 0 -and $leakCost -eq 0 -and $null -eq $anonBoot.profile) "pedidos=0, conversas=0, custo exposto=$leakCost"

$agNo = Get-Code { Invoke-RestMethod "$Base/api/agents/ping" }
$agBad = Get-Code { Invoke-RestMethod "$Base/api/agents/ping" -Headers @{ 'X-Fruvi-Agent-Key' = 'chave-errada-1234567890-abc' } }
$agOk = Get-Code { Invoke-RestMethod "$Base/api/agents/snapshot" -Headers @{ 'X-Fruvi-Agent-Key' = $AgentKey } }
Assert-Test '05. Gateway de agentes' ($agNo -eq 401 -and $agBad -eq 401 -and $agOk -eq 200) "semChave=$agNo, errada=$agBad, certa=$agOk"

# --- Admin ---
$adm = Api POST '/api/auth/login' $null @{ email = $AdminEmail; password = $AdminPassword }
$admToken = $adm.token
Assert-Test '06. Login admin' ($adm.user.role -eq 'admin' -and $null -eq $adm.user.passwordHash) "role=$($adm.user.role)"

# Janela de teste so para este script (dia 3 = depois de amanha, nunca fecha por horario)
$avail = Api GET '/api/delivery/availability' $null $null
$testDay = @($avail.days)[2].date
# horario novo a cada execucao: pedido entregue continua ocupando a vaga, entao nao da para reaproveitar
$run = [guid]::NewGuid().ToString('N').Substring(0,6)
$slotMain = "e2e-slot-$run"; $slotCap = "e2e-cap-$run"
# sobras de uma execucao interrompida lotam o horario de teste: limpa antes
Api GET '/api/orders' $admToken $null | ForEach-Object { $_ } | Where-Object { $_.deliverySlotId -like 'e2e-*' } | ForEach-Object { $null = ApiCode DELETE "/api/orders/$($_.id)?reason=limpeza%20de%20teste" $admToken $null }
$null = Api POST '/api/delivery/slots' $admToken @{ id = $slotMain; label = '12h-13h'; name = 'Teste'; startHour = 12; capacity = 3; cutoffMinutes = 0; active = $true }
$dl = @{ deliveryDate = $testDay; deliverySlot = $slotMain; zoneId = 'c2' }

$fakeSvg = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes('<svg onload=alert(1)></svg>'))
$xss = ApiCode POST '/api/media/upload-base64' $admToken @{ key = 'evil'; fileName = 'evil.png'; dataUrl = "data:image/png;base64,$fakeSvg" }
Assert-Test '07. Upload bloqueia SVG disfarcado' ($xss -eq 400) "HTTP $xss"

# --- Cliente novo ---
$stamp = [DateTime]::UtcNow.ToString('yyyyMMddHHmmss')
$email = "e2e.$stamp@teste.fruvi.dev"
$weak = ApiCode POST '/api/auth/register' $null @{ name = 'Teste Fraco'; email = "fraco.$stamp@teste.fruvi.dev"; password = '123456' }
$reg = Api POST '/api/auth/register' $null @{ name = 'Cliente E2E'; email = $email; password = 'Senha123forte' }
$cToken = $reg.token
$dup = ApiCode POST '/api/auth/register' $null @{ name = 'Dup'; email = $email.ToUpper(); password = 'Senha123forte' }
Assert-Test '08. Cadastro (senha fraca recusada, e-mail unico)' ($weak -eq 400 -and $reg.user.role -eq 'customer' -and $dup -eq 409) "fraca=$weak, dup=$dup"

$cAdmin = @(
  (ApiCode GET '/api/auth/users' $cToken $null),
  (ApiCode POST '/api/coupons' $cToken @{ code = 'HACK90'; type = 'pct'; value = 90 }),
  (ApiCode PATCH '/api/products/limao/toggle' $cToken $null),
  (ApiCode POST '/api/admin/reset-operations' $cToken @{ confirm = 'ZERAR' })
)
Assert-Test '09. Cliente nao acessa o Desk' (@($cAdmin | Where-Object { $_ -ne 403 }).Count -eq 0) ("codigos=" + ($cAdmin -join ','))

# Preco adulterado: app manda R$ 0,01 -> servidor cobra o preco do catalogo
$prod = @($anonBoot.products | Where-Object { $_.active -and $_.unit -eq '1 kg' -and $_.saleMode -eq 'kg' })[0]
$promo = 0
foreach ($c in @($anonBoot.campaigns | Where-Object { $_.active -and $_.discountPct -gt 0 })) {
  if ((($c.productIdsCsv -split ',') | ForEach-Object { $_.Trim() }) -contains $prod.id -and $c.discountPct -gt $promo) { $promo = $c.discountPct }
}
$eff = if ($promo -gt 0) { [math]::Max(0.5, [math]::Round($prod.price * (1 - $promo / 100), 2, [MidpointRounding]::AwayFromZero)) } else { $prod.price }
$expectedLine = [math]::Round($eff * 1.9, 2, [MidpointRounding]::AwayFromZero)
$o1 = Api POST '/api/orders' $cToken @{
  customerName = 'Cliente E2E'; address = 'R. Teste, 1'; couponCode = 'BEMVINDO15'
  deliveryDate = $dl.deliveryDate; deliverySlot = $dl.deliverySlot; zoneId = $dl.zoneId; allowEarlyDelivery = $true
  items = @(@{ productId = $prod.id; quantity = [int][math]::Ceiling(160 / $expectedLine); unitPrice = 0.01; label = '2 kg' })  # cupom vale a partir de R$ 150
}
$line = @($o1.lineItems)[0]
Assert-Test '10. Preco calculado no servidor (anti-fraude)' ([decimal]$line.unitPrice -eq [decimal]$expectedLine -and $o1.subtotal -gt 1) "$($prod.id) 2kg: app=0,01 servidor=$($line.unitPrice) (esperado $expectedLine), total=$($o1.total)"
Assert-Test '11. Cupom de 1a compra aceito no 1o pedido' ($o1.appliedCouponCode -eq 'BEMVINDO15') "cupom=$($o1.appliedCouponCode), desconto=$($o1.couponDiscount)"

$o2 = Api POST '/api/orders' $cToken @{ couponCode = 'BEMVINDO15'; deliveryDate = $dl.deliveryDate; deliverySlot = $dl.deliverySlot; zoneId = $dl.zoneId; items = @(@{ productId = $prod.id; quantity = 10; label = '1 kg' }) }
Assert-Test '12. Cupom de 1a compra recusado no 2o pedido' ($null -eq $o2.appliedCouponCode -and $o2.couponDiscount -eq 0 -and $o2.id -ne $o1.id) "2o pedido=$($o2.id), couponValid=$($o2.couponValid)"

$myOrders = Api GET '/api/orders' $cToken $null
$others = @($myOrders | Where-Object { $_.userId -ne $reg.user.id }).Count
$adminOrd = Api POST '/api/orders' $admToken @{ deliveryDate = $dl.deliveryDate; deliverySlot = $dl.deliverySlot; zoneId = $dl.zoneId; items = @(@{ productId = $prod.id; quantity = 1; label = '1 kg' }) }
$touch = @(
  (ApiCode PATCH "/api/orders/$($adminOrd.id)/logistics" $cToken @{ deliveryPlace = 'Hack' }),
  (ApiCode POST "/api/orders/$($adminOrd.id)/review" $cToken @{ stars = 1 }),
  (ApiCode PATCH "/api/orders/$($o1.id)/stage" $cToken @{ stage = 3 })
)
Assert-Test '13. Isolamento entre clientes' ($others -eq 0 -and @($myOrders).Count -eq 2 -and $touch[0] -eq 404 -and $touch[1] -eq 404 -and $touch[2] -eq 403) ("meus=$(@($myOrders).Count), alheios=$others, codigos=" + ($touch -join ','))

# Fluxo novo: Novo -> aceitar -> separar (local, 1 chamada) -> sair (cliente topou antecipar) -> entregue
$early = ApiCode POST "/api/orders/$($o1.id)/confirm-received" $cToken $null
$sepBeforeAccept = ApiCode POST "/api/orders/$($o1.id)/separation" $admToken @{ pickedItemIds = @(); complete = $false }
$acc = Api POST "/api/orders/$($o1.id)/accept" $admToken $null
$ids = @($o1.lineItems | ForEach-Object { $_.id })
$sepPartial = ApiCode POST "/api/orders/$($o1.id)/separation" $admToken @{ pickedItemIds = @(); complete = $true }
$sepDone = Api POST "/api/orders/$($o1.id)/separation" $admToken @{ pickedItemIds = $ids; complete = $true }
$disp = Api POST "/api/orders/$($o1.id)/dispatch" $admToken @{}
$deliv = Api POST "/api/orders/$($o1.id)/deliver" $admToken $null
$conf = Api POST "/api/orders/$($o1.id)/confirm-received" $cToken $null
$rev = Api POST "/api/orders/$($o1.id)/review" $cToken @{ stars = 5; tags = @('Fresquinho'); comment = 'Otimo' }
Assert-Test '14. Fluxo aceitar > separar > sair > entregar + avaliacao' ($early -eq 409 -and $sepBeforeAccept -eq 409 -and $o1.stage -eq -2 -and $acc.stage -eq -1 -and $sepPartial -eq 400 -and $sepDone.stage -eq 1 -and $disp.stage -eq 2 -and $disp.earlyDispatch -eq $true -and $deliv.stage -eq 3 -and $conf.confirmedByClient -and $rev.stars -eq 5) "novo=$($o1.stage), aceito=$($acc.stage), separado=$($sepDone.stage), rota=$($disp.stage), entregue=$($deliv.stage)"

$msg = Api POST '/api/conversations/conv-1/messages' $cToken @{ from = 'agent'; text = 'Oi, cade meu pedido?' }
$cBoot = Api GET '/api/state/bootstrap' $cToken $null
$aBoot = Api GET '/api/state/bootstrap' $admToken $null
$convId = "chat-$($reg.user.id)"
$aConv = @($aBoot.conversations | Where-Object { $_.id -eq $convId })[0]
$reply = Api POST "/api/conversations/$convId/messages" $admToken @{ from = 'agent'; text = 'Saiu para entrega!' }
Assert-Test '15. Chat isolado (cliente nao fala como atendente)' ($msg.from -eq 'client' -and @($cBoot.conversations).Count -eq 1 -and $cBoot.conversations[0].id -eq 'conv-1' -and $null -ne $aConv -and $reply.from -eq 'agent') "conversa=$convId"

$cp = Api POST '/api/auth/change-password' $cToken @{ currentPassword = 'Senha123forte'; newPassword = 'NovaSenha456' }
$relog = Api POST '/api/auth/login' $null @{ email = $email; password = 'NovaSenha456' }
$oldTokDead = $null
Start-Sleep -Seconds 11   # cache de sessao da API (10 s)
$oldTokDead = ApiCode GET '/api/auth/me' $cToken $null
$cToken = $cp.token       # a troca de senha derruba a sessao antiga; segue com a nova
Assert-Test '16. Troca de senha (derruba o token antigo, entrega um novo)' ($cp.changed -and $relog.token -and $oldTokDead -eq 401) "antigo=$oldTokDead"

$noConfirm = ApiCode POST '/api/admin/reset-operations' $admToken @{}
$adminAll = Api GET '/api/orders' $admToken $null
Assert-Test '17. Admin ve todos os pedidos; reset exige confirmacao' (@($adminAll).Count -ge 3 -and $noConfirm -eq 400) "pedidos=$(@($adminAll).Count), resetSemConfirmar=$noConfirm"

# --- Entrega: janela, lotacao e area ---
$item = @(@{ productId = $prod.id; quantity = 1; label = '1 kg' })
$noSlot = ApiCode POST '/api/orders' $cToken @{ items = $item; zoneId = 'c2' }
$full = Get-Code { Api POST '/api/orders' $cToken @{ items = $item; deliveryDate = $dl.deliveryDate; deliverySlot = $dl.deliverySlot; zoneId = 'c2' } }
$availNow = Api GET '/api/delivery/availability' $null $null
$e2eSlot = @(@($availNow.days)[2].slots | Where-Object { $_.id -eq $slotMain })[0]
Assert-Test '18. Pedido exige janela e respeita a lotacao' ($noSlot -eq 422 -and $full -eq 422 -and -not $e2eSlot.available -and $e2eSlot.open -eq $false -and $e2eSlot.reason -eq 'lotado') "semJanela=$noSlot, lotada=$full, vagas=$($e2eSlot.available) ($($e2eSlot.reason))"

$yesterday = ApiCode POST '/api/orders' $cToken @{ items = $item; deliveryDate = (Get-Date).AddDays(-1).ToString('yyyy-MM-dd'); deliverySlot = $slotMain; zoneId = 'c2' }
$farDay = ApiCode POST '/api/orders' $cToken @{ items = $item; deliveryDate = (Get-Date).AddDays(10).ToString('yyyy-MM-dd'); deliverySlot = $slotMain; zoneId = 'c2' }
Assert-Test '19. Dia no passado ou longe demais recusado' ($yesterday -eq 422 -and $farDay -eq 422) "ontem=$yesterday, +10d=$farDay"

$null = Api PATCH '/api/delivery/zones/c5/toggle' $admToken $null
$pubZones = @(Api GET '/api/delivery/zones' $null $null)
$inactiveZone = ApiCode POST '/api/orders' $cToken @{ items = $item; deliveryDate = $dl.deliveryDate; deliverySlot = 'manha'; zoneId = 'c5' }
$null = Api PATCH '/api/delivery/zones/c5/toggle' $admToken $null
$zoneHack = ApiCode POST '/api/delivery/zones' $cToken @{ name = 'Hack' }
Assert-Test '20. Zona desativada some e bloqueia pedido; cliente nao edita zonas' ($inactiveZone -eq 422 -and -not ($pubZones | Where-Object { $_.id -eq 'c5' }) -and $zoneHack -eq 403) "zonaInativa=$inactiveZone, publicoVeC5=$([bool]($pubZones | Where-Object { $_.id -eq 'c5' })), clienteCriaZona=$zoneHack"

$near = Api GET '/api/delivery/coverage?lat=-23.1857&lng=-46.8978' $null $null
$far = Api GET '/api/delivery/coverage?lat=-22.9068&lng=-43.1729' $null $null
Assert-Test '21. Cobertura por GPS (raio do hub)' ($near.covered -eq $true -and $far.covered -eq $false) "perto=$($near.distanceKm) km, Rio=$($far.distanceKm) km, raio=$($near.radiusKm)"


# --- Calendario: segunda a sabado, nunca domingo nem no mesmo dia ---
$availCal = Api GET '/api/delivery/availability' $null $null
$todayIso = (Get-Date).ToString('yyyy-MM-dd')
$daysOk = @($availCal.days | Where-Object { $d = [datetime]::ParseExact($_.date, 'yyyy-MM-dd', $null); $d.DayOfWeek -eq 'Sunday' -or $_.date -le $todayIso }).Count -eq 0
$sameDay = ApiCode POST '/api/orders' $cToken @{ items = $item; deliveryDate = $todayIso; deliverySlot = 'manha'; zoneId = 'c2' }
$nextSun = (Get-Date).AddDays(1); while ($nextSun.DayOfWeek -ne 'Sunday') { $nextSun = $nextSun.AddDays(1) }
$weekend = ApiCode POST '/api/orders' $cToken @{ items = $item; deliveryDate = $nextSun.ToString('yyyy-MM-dd'); deliverySlot = 'manha'; zoneId = 'c2' }
Assert-Test '22. Segunda a sabado, nunca domingo nem no mesmo dia' ($daysOk -and $sameDay -eq 422 -and $weekend -eq 422) "diasValidos=$daysOk, mesmoDia=$sameDay, domingo=$weekend"

# --- Saida antecipada: so com permissao do cliente (ou confirmacao do admin) ---
$null = Api POST "/api/orders/$($o2.id)/accept" $admToken $null
$null = Api POST "/api/orders/$($o2.id)/separation" $admToken @{ pickedItemIds = @($o2.lineItems | ForEach-Object { $_.id }); complete = $true }
$blockedEarly = Get-Code { Api POST "/api/orders/$($o2.id)/dispatch" $admToken @{} }
$legacyBlocked = ApiCode PATCH "/api/orders/$($o2.id)/stage" $admToken @{ stage = 2 }
$forced = Api POST "/api/orders/$($o2.id)/dispatch" $admToken @{ confirmEarly = $true }
$o2done = Api POST "/api/orders/$($o2.id)/deliver" $admToken $null
Assert-Test '23. Antecipar sem permissao do cliente exige confirmacao do admin' ($blockedEarly -eq 409 -and $legacyBlocked -eq 409 -and $forced.stage -eq 2 -and $forced.earlyDispatch -eq $true -and $o2done.deliveryTiming -eq 'early' -and $o2done.deliveryDiffDays -lt 0) "semConfirmar=$blockedEarly, rotaLegada=$legacyBlocked, entrega=$($o2done.deliveryTiming) ($($o2done.deliveryDiffDays) d)"

# --- Recusa ---
$rejNoReason = ApiCode POST "/api/orders/$($adminOrd.id)/reject" $admToken @{ reason = '  ' }
$rej = Api POST "/api/orders/$($adminOrd.id)/reject" $admToken @{ reason = 'Sem estoque de limao hoje' }
$accAfter = ApiCode POST "/api/orders/$($adminOrd.id)/accept" $admToken $null
$custReject = ApiCode POST "/api/orders/$($o2.id)/reject" $cToken @{ reason = 'x' }
Assert-Test '24. Recusa exige motivo, vira definitiva e e so do admin' ($rejNoReason -eq 400 -and $rej.stage -eq -3 -and $rej.rejectReason -like 'Sem estoque*' -and $accAfter -eq 409 -and $custReject -eq 403) "semMotivo=$rejNoReason, recusado=$($rej.stage), aceitarDepois=$accAfter, cliente=$custReject"

# --- M2: coleta de dados (eventos v2) ---
$sum0 = Api GET '/api/events/summary?days=1' $admToken $null
$sid = 'e2e-' + [guid]::NewGuid().ToString('N')
$noCons = Api POST '/api/events' $null @{ sessionId = $sid; consent = $false; events = @(@{ type = 'view_product'; productId = 'limao' }) }
$mixed = Api POST '/api/events' $null @{ sessionId = $sid; consent = $true; events = @(
  @{ type = 'impression'; productId = 'morango-organico'; sourceProductId = 'limao'; surface = 'cart'; position = 1; algorithmId = 'pair'; algorithmVersion = '0'; variant = 'shadow' },
  @{ type = 'click'; productId = 'morango-organico'; surface = 'cart'; position = 1 },
  @{ type = 'search_no_result'; query = '  Pitaya Roxa '; resultCount = 0 },
  @{ type = 'stockout_seen'; productId = 'limao' },
  @{ type = 'purchase'; productId = 'limao' },
  @{ type = 'impression'; productId = 'limao' },
  @{ type = 'hack'; productId = 'limao' }) }
$badSess = ApiCode POST '/api/events' $null @{ sessionId = 'x'; consent = $true; events = @(@{ type = 'view_product' }) }
$sum1 = Api GET '/api/events/summary?days=1' $admToken $null
$anonSum = ApiCode GET '/api/events/summary' $null $null
$custSum = ApiCode GET '/api/events/summary' $cToken $null
Assert-Test '25. Coleta v2: sem consentimento nada grava; compra/tipo invalido/sem superficie sao descartados' ($noCons.accepted -eq 0 -and $mixed.accepted -eq 4 -and $mixed.dropped -eq 3 -and $badSess -eq 400 -and ($sum1.total - $sum0.total) -eq 4) "semConsent=$($noCons.accepted), lote=$($mixed.accepted)/$($mixed.dropped), sessaoCurta=$badSess, delta=$($sum1.total - $sum0.total)"
Assert-Test '26. Resumo de dados coletados so para admin e com pistas de aprendizado' ($anonSum -eq 401 -and $custSum -eq 403 -and @($sum1.searchesWithoutResult | Where-Object { $_.query -eq 'pitaya roxa' }).Count -eq 1 -and @($sum1.algorithms | Where-Object { $_.algorithm -eq 'pair' -and $_.variant -eq 'shadow' }).Count -ge 1) "anon=$anonSum, cliente=$custSum, buscaSemResultado ok, algoritmo ok"
Assert-Test '27. Compra entra como evento gravado pelo servidor' ($sum1.purchasesTracked -ge 1) "compras rastreadas=$($sum1.purchasesTracked)"
# --- M1: ponte com o motor de agentes (so Desk/admin; nada muda de preco por aqui) ---
$brAnon = @((ApiCode GET '/api/bridge/status' $null $null), (ApiCode POST '/api/bridge/sync' $null $null), (ApiCode POST '/api/bridge/ping' $null $null))
$brCust = @((ApiCode GET '/api/bridge/status' $cToken $null), (ApiCode POST '/api/bridge/sync' $cToken $null))
Assert-Test '28. Ponte com o motor so para admin' (@($brAnon | Where-Object { $_ -ne 401 }).Count -eq 0 -and @($brCust | Where-Object { $_ -ne 403 }).Count -eq 0) ("visitante=" + ($brAnon -join ',') + ", cliente=" + ($brCust -join ','))
$br = Api GET '/api/bridge/status' $admToken $null
$syncCode = ApiCode POST '/api/bridge/sync' $admToken $null
$expect = if ($br.configuration -eq 'ready') { @(200, 409) } else { @(409) }
$leak = (($br | ConvertTo-Json -Depth 6) -match 'eyJ')   # token JWT nunca aparece na resposta
Assert-Test '29. Estado da ponte (semaforo) sem vazar token; sync recusado se nao configurada' (($br.light -in 'grey', 'green', 'yellow', 'red') -and $br.stockSynced -eq $false -and -not $leak -and ($syncCode -in $expect)) "luz=$($br.light), config=$($br.configuration), sync=$syncCode, estoque enviado=$($br.stockSynced)"

# --- Pagamento (gateway simulado em desenvolvimento) ---
$payItem = @(@{ productId = $prod.id; quantity = 1; label = '1 kg' })
$null = Api POST '/api/delivery/slots' $admToken @{ id = 'e2e-pay'; label = '14h-15h'; name = 'Teste pagamento'; startHour = 14; capacity = 20; cutoffMinutes = 0; active = $true }
$payBase = @{ items = $payItem; deliveryDate = $dl.deliveryDate; deliverySlot = 'e2e-pay'; zoneId = 'c2' }
$pstat = Api GET '/api/payments/status' $admToken $null
$badMethod = ApiCode POST '/api/orders' $cToken ($payBase + @{ paymentMethod = 'bitcoin' })
$po = Api POST '/api/orders' $cToken ($payBase + @{ paymentMethod = 'pix' })
$acceptEarly = ApiCode POST "/api/orders/$($po.id)/accept" $admToken $null
$stageEarly = ApiCode PATCH "/api/orders/$($po.id)/stage" $admToken @{ stage = 0 }
$strangerReg = Api POST '/api/auth/register' $null @{ name = 'Outro Cliente'; email = "outro.$([guid]::NewGuid().ToString('N').Substring(0,8))@teste.fruvi.dev"; password = 'Correta123' }
$strangerPay = ApiCode POST "/api/orders/$($po.id)/pay" $strangerReg.token @{ method = 'pix' }
$pay = Api POST "/api/orders/$($po.id)/pay" $cToken @{ method = 'pix' }
$pay2 = Api POST "/api/orders/$($po.id)/pay" $cToken @{ method = 'pix' }
$switch = ApiCode POST "/api/orders/$($po.id)/pay" $cToken @{ method = 'card' }
Assert-Test '35. Pedido com Pix nasce pendente: nao aceita nem avanca; cobranca so do dono e sem duplicar' ($badMethod -eq 400 -and $po.paymentStatus -eq 'pending' -and $acceptEarly -eq 409 -and $stageEarly -eq 409 -and $strangerPay -eq 404 -and $pay.pix.copyPaste -and $pay2.pix.copyPaste -eq $pay.pix.copyPaste -and $switch -eq 409) "aceitar=$acceptEarly, avancar=$stageEarly, estranho=$strangerPay, trocarMetodo=$switch"

# Trocar de ideia antes de pagar: Pix -> cartao -> Pix (o Pix antigo e cancelado; o novo e outro codigo)
$strangerSw = ApiCode POST "/api/orders/$($po.id)/payment/switch" $strangerReg.token @{ method = 'card' }
$badSw = ApiCode POST "/api/orders/$($po.id)/payment/switch" $cToken @{ method = 'bitcoin' }
$toCard = Api POST "/api/orders/$($po.id)/payment/switch" $cToken @{ method = 'card' }
$backPix = Api POST "/api/orders/$($po.id)/pay" $cToken @{ method = 'pix' }
Assert-Test '35b. Trocar a forma de pagamento antes de pagar: Pix vira cartao e volta, com Pix novo; so o dono troca' ($strangerSw -eq 404 -and $badSw -eq 400 -and $toCard.method -eq 'card' -and -not $toCard.pix -and $backPix.method -eq 'pix' -and $backPix.pix.copyPaste -and $backPix.pix.copyPaste -ne $pay.pix.copyPaste) "estranho=$strangerSw, invalido=$badSw, metodo=$($toCard.method), novoPix=$([bool]($backPix.pix.copyPaste -ne $pay.pix.copyPaste))"

# 36 e 37 usam o botao de simular do gateway de mentira: so existem quando o servidor nao esta com o Mercado Pago de teste
if ($pstat.simulated) {
$sim1 = Api POST '/api/payments/dev/simulate' $admToken @{ orderId = $po.id; status = 'approved'; amount = 0.01 }
$still = Api GET "/api/orders/$($po.id)/payment" $cToken $null
$sim2 = Api POST '/api/payments/dev/simulate' $admToken @{ orderId = $po.id; status = 'approved'; amount = $po.total }
$sim3 = Api POST '/api/payments/dev/simulate' $admToken @{ orderId = $po.id; status = 'approved'; amount = $po.total }
$paid = Api GET "/api/orders/$($po.id)/payment" $cToken $null
$acceptOk = ApiCode POST "/api/orders/$($po.id)/accept" $admToken $null
$plog = @(Api GET "/api/orders/$($po.id)/payment-log" $admToken $null | ForEach-Object { $_.event })
Assert-Test '36. Valor menor nao paga; valor certo paga uma unica vez; so entao o pedido pode ser aceito; tudo auditado' ($sim1.outcome -eq 'mismatch' -and $still.status -eq 'pending' -and $sim2.outcome -eq 'paid' -and $sim3.outcome -eq 'already_paid' -and $paid.status -eq 'paid' -and $acceptOk -eq 200 -and ($plog -contains 'created') -and ($plog -contains 'mismatch') -and ($plog -contains 'paid')) "mismatch=$($sim1.outcome), pago=$($sim2.outcome), repetido=$($sim3.outcome), aceitar=$acceptOk, log=$($plog -join ',')"

$co = Api POST '/api/orders' $cToken ($payBase + @{ paymentMethod = 'card' })
$cp = Api POST "/api/orders/$($co.id)/pay" $cToken @{ method = 'card' }
$wh0 = ApiCode POST '/api/payments/webhook/mercadopago?type=payment' $null $null
$whUnknown = Api POST '/api/payments/webhook/mercadopago?type=payment&data.id=123456789' $null $null
$cardId = ($cp.checkoutUrl -split '/')[-1]
$null = Api POST '/api/payments/dev/simulate' $admToken @{ orderId = $co.id; status = 'rejected' }
$afterReject = Api GET "/api/orders/$($co.id)/payment" $cToken $null
$whOk = Api POST "/api/payments/webhook/mercadopago?type=payment&data.id=$cardId" $null $null
$null = Api POST '/api/payments/dev/simulate' $admToken @{ orderId = $co.id; status = 'approved' }
$cardPaid = Api GET "/api/orders/$($co.id)/payment" $cToken $null
Assert-Test '37. Cartao: link do checkout, recusa mantem pendente; webhook sem id=401, id desconhecido ignorado; aprovado paga' ($cp.checkoutUrl -like 'https://*' -and $wh0 -eq 401 -and $whUnknown.ignored -eq $true -and $afterReject.status -eq 'pending' -and $cardPaid.status -eq 'paid') "semId=$wh0, desconhecido=$($whUnknown.ignored), aposRecusa=$($afterReject.status), final=$($cardPaid.status)"
} else {
  Write-Output '[SKIP] 36/37. Simulacao de pagamento - o servidor esta com o Mercado Pago de teste (sem gateway de mentira)'
}

$mo = Api POST '/api/orders' $cToken ($payBase + @{ paymentMethod = 'pix' })
$noReason = ApiCode POST "/api/orders/$($mo.id)/payment/mark-paid" $admToken @{ reason = '' }
$custMark = ApiCode POST "/api/orders/$($mo.id)/payment/mark-paid" $cToken @{ reason = 'eu paguei' }
$mark = Api POST "/api/orders/$($mo.id)/payment/mark-paid" $admToken @{ reason = 'Dinheiro na entrega' }
$markTwice = ApiCode POST "/api/orders/$($mo.id)/payment/mark-paid" $admToken @{ reason = 'de novo' }
$noPay = ApiCode GET "/api/orders/$($mo.id)/payment" $null $null
Assert-Test '38. Marcar como pago a mao exige motivo e admin, so uma vez; pagamento exige login' ($noReason -eq 400 -and $custMark -eq 403 -and $mark.status -eq 'paid' -and $markTwice -eq 409 -and $noPay -eq 401) "semMotivo=$noReason, cliente=$custMark, repetido=$markTwice, anonimo=$noPay"

# PAG-01: resposta perdida. Reenviar o mesmo codigo nao cria outro pedido e o app consegue perguntar se chegou
$rk = [guid]::NewGuid().ToString('N')
$r1 = Api POST '/api/orders' $cToken ($payBase + @{ paymentMethod = 'pix'; requestKey = $rk })
$r2 = Api POST '/api/orders' $cToken ($payBase + @{ paymentMethod = 'pix'; requestKey = $rk })
$rf = Api GET "/api/orders/attempt/$rk" $cToken $null
$rs = ApiCode GET "/api/orders/attempt/$rk" $strangerReg.token $null
$rn = ApiCode GET "/api/orders/attempt/$([guid]::NewGuid().ToString('N'))" $cToken $null
Assert-Test '38b. Envio repetido devolve o mesmo pedido; o app recupera a tentativa; so o dono' ($r1.id -and $r2.id -eq $r1.id -and $rf.id -eq $r1.id -and $rs -eq 404 -and $rn -eq 404) "primeiro=$($r1.id), repetido=$($r2.id), achado=$($rf.id), estranho=$rs, inexistente=$rn"

# ---------- Fase 02: vagas, cancelamento, historico e pendencias ----------
function NewClient($tag) { (Api POST '/api/auth/register' $null @{ name = "Cliente $tag"; email = "f2.$tag.$([guid]::NewGuid().ToString('N').Substring(0,8))@teste.fruvi.dev"; password = 'Correta123' }).token }
$ca = NewClient 'a'; $cb = NewClient 'b'; $cc = NewClient 'c'
$null = Api POST '/api/delivery/slots' $admToken @{ id = $slotCap; label = '16h-17h'; name = 'Teste vaga'; startHour = 16; capacity = 1; cutoffMinutes = 0; active = $true }
$capBody = @{ items = $payItem; deliveryDate = $dl.deliveryDate; deliverySlot = $slotCap; zoneId = 'c2' }
$race = @($ca, $cb) | ForEach-Object -Parallel {
  try { $r = Invoke-RestMethod "$using:Base/api/orders" -Method POST -Headers @{ Authorization = "Bearer $_" } -ContentType 'application/json' -Body ($using:capBody | ConvertTo-Json -Depth 6); "ok:$($r.id)" }
  catch { "erro:$([int]$_.Exception.Response.StatusCode)" }
}
$won = @($race | Where-Object { $_ -like 'ok:*' }); $lost = @($race | Where-Object { $_ -eq 'erro:422' })
Assert-Test '41. Duas compras ao mesmo tempo na ultima vaga: so uma entra' ($won.Count -eq 1 -and $lost.Count -eq 1) "$($race -join ', ')"
$capId = $won[0].Substring(3)

$noReason = ApiCode DELETE "/api/orders/$capId" $admToken $null
$custCancel = ApiCode POST "/api/orders/$capId/cancel" $ca @{ reason = 'nao quero' }
$cancelled = Api POST "/api/orders/$capId/cancel" $admToken @{ reason = 'teste de cancelamento' }
$twiceCancel = ApiCode POST "/api/orders/$capId/cancel" $admToken @{ reason = 'de novo' }
$revive = ApiCode PATCH "/api/orders/$capId/stage" $admToken @{ stage = 0 }
$after = Api POST '/api/orders' $cc $capBody
Assert-Test '42. Cancelar exige motivo e equipe, vale uma vez, nao volta e libera a vaga' ($noReason -eq 400 -and $custCancel -eq 403 -and $cancelled.reservationStatus -eq 'cancelled' -and $twiceCancel -eq 409 -and $revive -eq 409 -and $after.id) "semMotivo=$noReason, cliente=$custCancel, repetido=$twiceCancel, reviver=$revive, novo=$($after.id)"

$null = Api DELETE "/api/orders/$($after.id)?reason=pedido%20duplicado" $admToken $null
$live = @(Api GET '/api/orders' $admToken $null | ForEach-Object { $_ } | Where-Object { $_.id -eq $after.id })
$kept = @(Api GET '/api/orders?archived=true' $admToken $null | ForEach-Object { $_ } | Where-Object { $_.id -eq $after.id })
$hist = @(Api GET "/api/orders/$($after.id)/history" $admToken $null | ForEach-Object { $_ })
$histCust = ApiCode GET "/api/orders/$($after.id)/history" $cc $null
Assert-Test '43. Excluir so arquiva: registro e historico ficam, com quem e por que' ($live.Count -eq 0 -and $kept.Count -eq 1 -and $hist[-1].reason -eq 'pedido duplicado' -and $hist[-1].actor -like 'equipe:*' -and $histCust -eq 403) "naFila=$($live.Count), arquivado=$($kept.Count), historico=$($hist.Count), cliente=$histCust"

$paid = Api POST '/api/orders' $ca ($payBase + @{ paymentMethod = 'pix' })
$null = Api POST "/api/orders/$($paid.id)/payment/mark-paid" $admToken @{ reason = 'recebido em dinheiro' }
$null = Api POST "/api/orders/$($paid.id)/cancel" $admToken @{ reason = 'faltou fruta' }
$issue = @(Api GET '/api/finance/issues?status=open' $admToken $null | ForEach-Object { $_ } | Where-Object { $_.orderId -eq $paid.id })
$shortText = ApiCode POST "/api/finance/issues/$($issue[0].id)/resolve" $admToken @{ resolution = 'ok' }
$issueCust = ApiCode GET '/api/finance/issues' $ca $null
$solved = ApiCode POST "/api/finance/issues/$($issue[0].id)/resolve" $admToken @{ resolution = 'devolvido por Pix (teste)' }
$solvedAgain = ApiCode POST "/api/finance/issues/$($issue[0].id)/resolve" $admToken @{ resolution = 'devolvido de novo' }
Assert-Test '44. Cancelado e pago vira pendencia; so a equipe resolve, uma vez' ($issue.Count -eq 1 -and $issue[0].kind -eq 'cancelled_paid' -and $shortText -eq 400 -and $issueCust -eq 403 -and $solved -lt 300 -and $solvedAgain -eq 409) "pendencias=$($issue.Count), curto=$shortText, cliente=$issueCust, resolver=$solved, deNovo=$solvedAgain"

$cash = NewClient 'd'
$null = Api POST '/api/delivery/slots' $admToken @{ id = 'e2e-pay'; label = '14h-15h'; name = 'Teste pagamento'; startHour = 14; capacity = 40; cutoffMinutes = 0; active = $true }
$codes = 1..4 | ForEach-Object { ApiCode POST '/api/orders' $cash $payBase }
Assert-Test '45. Pagamento na entrega: no maximo 3 pedidos aguardando confirmacao' ($codes[2] -lt 300 -and $codes[3] -eq 422) "$($codes -join ', ')"

$rk2 = [guid]::NewGuid().ToString('N')
$same = 1..2 | ForEach-Object -Parallel {
  try { (Invoke-RestMethod "$using:Base/api/orders" -Method POST -Headers @{ Authorization = "Bearer $using:cb" } -ContentType 'application/json' -Body (($using:payBase + @{ paymentMethod = 'pix'; requestKey = $using:rk2 }) | ConvertTo-Json -Depth 6)).id } catch { "erro:$([int]$_.Exception.Response.StatusCode)" }
}
Assert-Test '46. O mesmo envio duas vezes ao mesmo tempo gera um pedido so' (@($same).Count -eq 2 -and $same[0] -like 'FRV-*' -and $same[0] -eq $same[1]) "$($same -join ', ')"
foreach ($o in @(Api GET '/api/orders' $admToken $null | ForEach-Object { $_ } | Where-Object { $_.deliverySlotId -in $slotCap, 'e2e-pay' -and $_.stage -ne -3 -and $_.userId -ne $po.userId })) { $null = ApiCode POST "/api/orders/$($o.id)/cancel" $admToken @{ reason = 'limpeza de teste' } }

# --- Login blindado: trava por conta, sessao revogavel, recuperar senha ---
Start-Sleep -Seconds 61   # zera a janela de 15 req/min por IP antes da rajada de ataque
$atkMail = "atk.$([guid]::NewGuid().ToString('N').Substring(0,8))@teste.fruvi.dev"
$reg = Api POST '/api/auth/register' $null @{ name = 'Teste Ataque'; email = $atkMail; password = 'Correta123' }
$oldTok = $reg.token
$codes = @(); 1..5 | ForEach-Object { $codes += (ApiCode POST '/api/auth/login' $null @{ email = $atkMail; password = "errada$_" }) }
$okDuring = ApiCode POST '/api/auth/login' $null @{ email = $atkMail; password = 'Correta123' }
$ghost = "fantasma.$([guid]::NewGuid().ToString('N').Substring(0,8))@teste.fruvi.dev"
$gc = @(); 1..5 | ForEach-Object { $gc += (ApiCode POST '/api/auth/login' $null @{ email = $ghost; password = "x$_" }) }
$ghostAfter = ApiCode POST '/api/auth/login' $null @{ email = $ghost; password = 'qualquer1' }
Assert-Test '32. 5 senhas erradas travam a conta (mesmo com a certa) e e-mail inexistente age igual' (@($codes | Where-Object { $_ -ne 401 }).Count -eq 0 -and $okDuring -eq 429 -and $ghostAfter -eq 429 -and @($gc | Where-Object { $_ -ne 401 }).Count -eq 0) "erradas=$($codes -join ','), certaTravada=$okDuring, inexistente=$ghostAfter"

Start-Sleep -Seconds 61
$mail2 = "sess.$([guid]::NewGuid().ToString('N').Substring(0,8))@teste.fruvi.dev"
$r2 = Api POST '/api/auth/register' $null @{ name = 'Teste Sessao'; email = $mail2; password = 'Correta123' }
$meOk = ApiCode GET '/api/auth/me' $r2.token $null
$out = ApiCode POST '/api/auth/logout-all' $r2.token $null
Start-Sleep -Seconds 11   # cache de sessao (10 s) na propria API
$meOld = ApiCode GET '/api/auth/me' $r2.token $null
$relog = Api POST '/api/auth/login' $null @{ email = $mail2; password = 'Correta123' }
$meNew = ApiCode GET '/api/auth/me' $relog.token $null
Assert-Test '33. Sair de todos os aparelhos derruba o token antigo; novo login funciona' ($meOk -eq 200 -and $out -eq 200 -and $meOld -eq 401 -and $meNew -eq 200) "antes=$meOk, logoutAll=$out, tokenAntigo=$meOld, tokenNovo=$meNew"

$fg1 = Api POST '/api/auth/forgot-password' $null @{ email = $mail2 }
$fg2 = Api POST '/api/auth/forgot-password' $null @{ email = $ghost }
$badReset = ApiCode POST '/api/auth/reset-password' $null @{ token = 'x' * 43; newPassword = 'Nova12345' }
$shortPw = ApiCode POST '/api/auth/reset-password' $null @{ token = 'x' * 43; newPassword = '123' }
Assert-Test '34. Recuperar senha: resposta igual p/ e-mail existente e inexistente; token falso e senha fraca recusados' ($fg1.sent -eq $true -and $fg2.sent -eq $true -and $fg1.message -eq $fg2.message -and $badReset -eq 400 -and $shortPw -eq 400) "iguais=$($fg1.message -eq $fg2.message), tokenFalso=$badReset, senhaFraca=$shortPw"

# --- M3: caixa de aprovacao, chave geral e auditoria ---
$ibAnon = @((ApiCode GET '/api/bridge/inbox' $null $null), (ApiCode POST '/api/bridge/control' $null @{ paused = $true }), (ApiCode POST '/api/bridge/proposals' $null @{ productId = 'limao'; price = 1 }), (ApiCode POST '/api/bridge/proposals/x/approve' $null $null))
$ibCust = @((ApiCode GET '/api/bridge/inbox' $cToken $null), (ApiCode POST '/api/bridge/control' $cToken @{ paused = $true }), (ApiCode POST '/api/bridge/proposals/x/approve' $cToken $null))
Assert-Test '30. Caixa e chave geral so para admin' (@($ibAnon | Where-Object { $_ -ne 401 }).Count -eq 0 -and @($ibCust | Where-Object { $_ -ne 403 }).Count -eq 0) ("visitante=" + ($ibAnon -join ',') + ", cliente=" + ($ibCust -join ','))
$null = Api POST '/api/bridge/control' $admToken @{ paused = $true; reason = 'e2e' }
$onBox = Api GET '/api/bridge/inbox' $admToken $null
$propPaused = Get-Code { Api POST '/api/bridge/proposals' $admToken @{ productId = 'limao'; price = 7 } }
$syncPaused = ApiCode POST '/api/bridge/sync' $admToken $null
$null = Api POST '/api/bridge/control' $admToken @{ paused = $false }
$offBox = Api GET '/api/bridge/inbox' $admToken $null
$unknownApprove = ApiCode POST '/api/bridge/proposals/nao-existe/approve' $admToken $null
$kinds = @($offBox.audit | ForEach-Object { $_.event })
Assert-Test '31. Kill switch bloqueia proposta/envio e fica na auditoria; aprovar inexistente da 404' ($onBox.paused -eq $true -and $offBox.paused -eq $false -and $propPaused -eq 409 -and $syncPaused -eq 409 -and $unknownApprove -eq 404 -and ($kinds -contains 'kill_switch.on') -and ($kinds -contains 'kill_switch.off')) "pausado=$($onBox.paused), proposta=$propPaused, envio=$syncPaused, inexistente=$unknownApprove, auditoria ok"

# limpeza
foreach ($id in @($o1.id, $o2.id, $adminOrd.id)) { Api DELETE "/api/orders/$($id)?reason=limpeza%20de%20teste" $admToken $null | Out-Null }
# horario com pedido nao pode ser apagado: nesse caso fica desativado
foreach ($sid in @($slotMain, $slotCap)) {
  if ((ApiCode DELETE "/api/delivery/slots/$sid" $admToken $null) -ge 400) { $null = ApiCode POST '/api/delivery/slots' $admToken @{ id = $sid; label = 'teste'; name = 'Teste'; startHour = 12; capacity = 1; cutoffMinutes = 0; active = $false } }
}
$allOrders = Api GET '/api/orders' $admToken $null
foreach ($leftover in $allOrders) { if ($leftover.deliverySlotId -eq 'e2e-pay') { Api DELETE "/api/orders/$($leftover.id)?reason=limpeza%20de%20teste" $admToken $null | Out-Null } }
if ((ApiCode DELETE '/api/delivery/slots/e2e-pay' $admToken $null) -ge 400) { $null = ApiCode POST '/api/delivery/slots' $admToken @{ id = 'e2e-pay'; label = '14h-15h'; name = 'Teste'; startHour = 14; capacity = 1; cutoffMinutes = 0; active = $false } }

Write-Output ""
Write-Output ("RESUMO: {0} aprovados | {1} falhas" -f $passed, $failed.Count)
Write-Output "Obs.: o cliente de teste $email continua no banco (nao ha rota para apagar usuario)."
if ($failed.Count -gt 0) { throw ("Falhas: " + ($failed -join '; ')) }
