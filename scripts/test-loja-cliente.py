"""Fase 04F: o que o cliente faz no dia a dia, pela tela, e o que fica gravado depois de recarregar.
Uso: python -X utf8 scripts/test-loja-cliente.py http://localhost:5191 [pasta-para-prints ou -]   (só servidor local, pagamento simulado)"""
import json, os, sys, time, uuid, urllib.request, urllib.error
from playwright.sync_api import sync_playwright
BASE = sys.argv[1].rstrip("/"); OUT = sys.argv[2] if len(sys.argv) > 2 and sys.argv[2] != "-" else None; PARTE = sys.argv[3] if len(sys.argv) > 3 else "ab"
assert BASE.split("//")[1].split(":")[0] in ("localhost", "127.0.0.1"), "somente servidor local"
fails, total = [], 0
def api(m, p, t=None, b=None):
    r = urllib.request.Request(BASE + p, method=m, data=json.dumps(b).encode() if b is not None else None, headers={"Content-Type": "application/json", "X-Forwarded-For": "10.8.0.1"})
    if t: r.add_header("Authorization", "Bearer " + t)
    try:
        with urllib.request.urlopen(r, timeout=60) as x: raw = x.read(); return json.loads(raw) if raw else {}
    except urllib.error.HTTPError as e: return {"erro": e.code, "corpo": e.read()[:300].decode("utf8", "ignore")}
def check(n, ok, d=""):
    global total; total += 1; print(("ok   " if ok else "ERRO ") + n + ("" if ok else f"  → {str(d)[:900]}"), flush=True)
    if not ok: fails.append(n)
adm = api("POST", "/api/auth/login", None, {"email": "rafael@fruvi.com.br", "password": "fruvi123"})["token"]
for h in api("GET", "/api/delivery/availability")["days"][0]["slots"]: api("POST", "/api/delivery/slots", adm, {"id": h["id"], "label": h["label"], "capacity": 500})
FALSO = r"/Pagamento (confirmado|aprovado)|Pago ✓/"
with sync_playwright() as pw:
    br = pw.chromium.launch(); guardado = {}
    def fora(rota):
        u = rota.request.url
        if u.startswith(BASE) or not u.startswith("http"): return rota.fallback()
        if u not in guardado:
            try: x = rota.fetch(timeout=15000); guardado[u] = dict(status=x.status, headers={k: v for k, v in x.headers.items() if k in ("content-type", "access-control-allow-origin")}, body=x.body())
            except Exception: guardado[u] = None
        return rota.fulfill(**guardado[u]) if guardado[u] else rota.abort()
    def loja(sacola=True):
        conta = f"fal-{uuid.uuid4().hex[:8]}@exemplo.test"; t = api("POST", "/api/auth/register", None, {"name": "Cliente Teste", "email": conta, "password": "Teste12345", "phone": "11999990000"})["token"]
        api("POST", "/api/profile/addresses", t, {"label": "Casa", "street": "Rua de Teste, 100", "neighborhood": "Centro", "city": "Jundiaí", "isDefault": True, "placeType": "casa"})
        cx = br.new_context(viewport={"width": 390, "height": 780}, locale="pt-BR", service_workers="block"); cx.route("**/*", fora); pg = cx.new_page(); pg.set_default_timeout(25000); pg.erros = []; pg.on("pageerror", lambda e: pg.erros.append(str(e)[:150])); pg.on("dialog", lambda d: (pg.falas.append(d.message), d.accept())); pg.falas = []
        pg.goto(BASE + "/", wait_until="domcontentloaded"); pg.wait_for_function("window.FruviApi && FruviApi.connected && state.products.length")
        pg.evaluate("e => FruviApi.login(e, 'Teste12345')", conta); pg.reload(wait_until="domcontentloaded"); pg.wait_for_function("FruviApi.connected && FruviApi.token && state.products.length && (state.deliveryAvail?.days || state.deliveryAvail)")
        pg.wait_for_timeout(600); pg.t = t
        pg.evaluate("""() => { window.avisos = []; const f = window.showToast; window.showToast = (...a) => { avisos.push(String(a[0])); return f(...a); }; }""")
        if sacola: enche(pg)
        return pg
    def enche(pg):
        pg.evaluate("""() => { state.cart = []; state.products.filter(p => p.active && p.stock !== 0).slice(0, 2).forEach(p => addQuickProduct(p.id)); state.payMethod = 'pix'; ddRcv().ack = true;
          const d = (state.deliveryAvail.days || state.deliveryAvail).slice().reverse().find(d => d.slots.some(s => s.open)); const dd = DELIVERY_DAYS.find(x => x.iso === d.date) || DELIVERY_DAYS[DELIVERY_DAYS.length - 1]; state.orderDayId = dd.id; state.orderSlot = d.slots.find(s => s.open).label; }""")
    pedidos = lambda pg: api("GET", "/api/orders", pg.t); texto = lambda pg: pg.evaluate("() => document.body.innerText"); diz_pago = lambda pg: pg.evaluate(f"() => {FALSO}.test([...document.querySelectorAll('h1,h2,h3,b,strong,.ddk-ok,[role=dialog] *')].filter(e => e.offsetWidth).map(e => e.innerText).join(' ')) || (state.paySuccess && state.payResult === 'paid')")
    compra = lambda pg, ms=2500: (pg.evaluate("() => { avisos.length = 0; placeOrder(); }"), pg.wait_for_timeout(ms)); foto = lambda pg, n: OUT and (os.makedirs(OUT, exist_ok=True), pg.screenshot(path=f"{OUT}/{n}.jpg", type="jpeg", quality=60)); lista = lambda x: x if isinstance(x, list) else x.get("items", x)
    def recarrega(pg): pg.reload(wait_until="domcontentloaded"); pg.wait_for_function("window.FruviApi && FruviApi.connected && state.products.length && state.deliveryAvail"); pg.wait_for_timeout(900); pg.evaluate("() => { window.avisos = []; const f = window.showToast; window.showToast = (...a) => { avisos.push(String(a[0])); return f(...a); }; }")
    vai = lambda pg, t: (pg.evaluate("t => ddGo(t)", t), pg.wait_for_timeout(450))
    pg = loja(False); p1, p2 = pg.evaluate("() => state.products.filter(p => p.active && p.stock !== 0).slice(0, 2).map(p => p.id)")
    # busca
    vai(pg, "busca"); nome = pg.evaluate("i => getProd(i).name", p1); pg.locator("input[type=search], input[placeholder*=Buscar]").locator("visible=true").first.fill(nome[:5]); pg.wait_for_timeout(700); check("busca acha o produto pelo começo do nome", nome in texto(pg), nome); foto(pg, "busca")
    # favoritos
    pg.evaluate("i => toggleProdFavorite(i)", p1); pg.wait_for_timeout(700); recarrega(pg); check("favorito continua depois de recarregar", pg.evaluate("i => !!state.prodFavorites[i]", p1)); pg.evaluate("i => toggleProdFavorite(i)", p1); pg.wait_for_timeout(700); recarrega(pg); check("tirar dos favoritos também fica", not pg.evaluate("i => !!state.prodFavorites[i]", p1))
    # perfil pela tela
    vai(pg, "perfil"); pg.evaluate("() => [...document.querySelectorAll('button')].find(b => b.offsetWidth && /dados|perfil|conta/i.test(b.innerText) && /openProf|ddGo|dados|Dados/.test(b.getAttribute('onclick') || ''))?.click()"); pg.wait_for_timeout(600)
    if not pg.locator("#ddProfName").count(): vai(pg, "dados")
    if pg.locator("#ddProfName").count(): pg.fill("#ddProfName", "Maria da Feira"); pg.fill("#ddProfPhone", "11988887777"); pg.locator("button[onclick='ddSaveProfileDados()']").click(); pg.wait_for_timeout(900)
    recarrega(pg); check("nome e telefone editados ficam gravados", pg.evaluate("() => [state.userName, (state.userPhone || '').replace(/\\D/g, '')]") == ["Maria da Feira", "11988887777"], pg.evaluate("() => [state.userName, state.userPhone]"))
    # sacola: quantidade, cupom ruim e bom
    api("POST", "/api/coupons", adm, {"code": "DIA10", "type": "pct", "value": 10, "minOrder": 0, "description": "10%", "expires": "2027-12-31", "reason": "campanha"}); recarrega(pg); enche(pg); antes = pg.evaluate("() => getCartStats().total"); pg.evaluate("() => applyCouponCode('NAOEXISTE')"); check("cupom que não existe é recusado", pg.evaluate("() => !state.appliedCoupon && getCartStats().total") == antes)
    pg.evaluate("() => { applyCouponCode('DIA10'); }"); vai(pg, "sacola"); foto(pg, "sacola"); com = pg.evaluate("() => getCartStats().total"); check("cupom baixa o total na sacola", com < antes, (antes, com, pg.evaluate("() => [avisos, state.appliedCoupon, getCartStats(), state.cart]")))
    # compra com Pix, troca para cartão e volta
    pg.evaluate("() => { ddRcv().ack = true; }"); compra(pg); l = lista(pedidos(pg)); check("pedido gravado com o mesmo total da sacola mais a entrega", len(l) == 1 and abs(l[0]["total"] - l[0]["deliveryFee"] - com) < .005, (com, l and l[0]["total"], pg.evaluate("() => avisos"))); oid = l[0]["id"]; foto(pg, "pix")
    pg.evaluate("i => ddSwitchPay(i, 'card')", oid); pg.wait_for_timeout(1500); check("troca de Pix para cartão no servidor", lista(pedidos(pg))[0]["paymentMethod"] == "card", lista(pedidos(pg))[0]["paymentMethod"]); foto(pg, "cartao")
    pg.evaluate("i => ddSwitchPay(i, 'pix')", oid); pg.wait_for_timeout(1500); check("e volta para Pix, ainda sem dizer pago", lista(pedidos(pg))[0]["paymentMethod"] == "pix" and not diz_pago(pg))
    api("POST", "/api/payments/dev/simulate", adm, {"orderId": oid, "status": "approved"}); api("POST", f"/api/orders/{oid}/accept", adm); its = api("GET", f"/api/finance/orders/{oid}", adm)["items"]; api("POST", f"/api/orders/{oid}/separation", adm, {"pickedItemIds": [x["lineId"] for x in its], "complete": True}); api("POST", f"/api/orders/{oid}/dispatch", adm, {"confirmEarly": True}); api("POST", f"/api/orders/{oid}/deliver", adm); recarrega(pg)
    # avaliação pela tela
    pg.evaluate("i => { const o = [state.order, ...(state.orderHistory || [])].find(x => x && x.id === i); if (o) state.order = o; ddGo('rastreio'); }", oid); pg.wait_for_timeout(800); foto(pg, "entregue"); e = pg.locator("button[onclick='ddSetPostRating(4)']"); tem = e.count() > 0
    if tem: e.first.click(); pg.wait_for_timeout(300); pg.locator("button[onclick='ddSubmitPostRating()']").first.click(); pg.wait_for_timeout(1000)
    rev = api("GET", f"/api/orders/{oid}/review", adm); o = lista(pedidos(pg))[0]; check("avaliação de 4 estrelas gravada", tem and (rev.get("stars") == 4 or o.get("rating") == 4 or (o.get("review") or {}).get("stars") == 4), (tem, rev, {k: v for k, v in o.items() if "rat" in k.lower() or "rev" in k.lower()}))
    # comprar de novo
    recarrega(pg); h = pg.evaluate("i => { const o = (state.orderHistory || []).find(x => x.id === i); state.cart = []; if (o) reorderHistory(i); return [!!o, state.cart.map(c => [c.prodId, c.qty])]; }", oid); quer = sorted([x["productId"], x["quantity"]] for x in o["lineItems"]); check("comprar de novo repete os itens do pedido", h[0] and sorted(h[1]) == quer, (h, quer)); check("comprar de novo usa o preço da promoção de hoje", pg.evaluate("() => state.cart.every(c => { const p = getProd(c.prodId), pt = getProductPortions(p).find(x => x.label === c.variant.split(' · ')[0]); return c.unitPrice === (pt ? getPortionUnitPrice(p, pt.id) : ddEffectivePrice(p)); })"))
    sab = pg.evaluate("() => state.cart.map(c => [c.variant, c.unitPrice, getProd(c.prodId).price, c.qty])"); velho = [(x["label"], x["unitPrice"], x["quantity"]) for x in o["lineItems"]]; print("     de novo:", sab, "| antes:", velho); foto(pg, "de-novo")
    api("POST", "/api/products/" + o["lineItems"][0]["productId"] + "/active", adm, {"active": False}); q = api("PATCH", "/api/products/" + o["lineItems"][0]["productId"], adm, {"active": False}); recarrega(pg); parou = pg.evaluate("i => getProd(i)?.active", o["lineItems"][0]["productId"]); d = pg.evaluate("i => { state.cart = []; avisos.length = 0; reorderHistory(i); return [state.cart.map(c => c.prodId), avisos]; }", oid)
    check("produto pausado não volta para a sacola ao comprar de novo", parou is False and o["lineItems"][0]["productId"] not in d[0], (parou, d, q)) 
    pg.evaluate("() => { state.cart = []; const p = state.products.find(p => p.active && p.stock !== 0 && p.unit === '1 kg'); const f = getProductPortions(p).find(x => x.id === 'familia'); state.cart.push({ prodId: p.id, variant: f.label, unitPrice: getPortionUnitPrice(p, 'familia'), qty: 1 }); const d = (state.deliveryAvail.days || state.deliveryAvail).slice().reverse().find(d => d.slots.some(s => s.open)); const dd = DELIVERY_DAYS.find(x => x.iso === d.date) || DELIVERY_DAYS[DELIVERY_DAYS.length - 1]; state.orderDayId = dd.id; state.orderSlot = d.slots.find(s => s.open).label; ddRcv().ack = true; }"); compra(pg)
    n = next(x for x in lista(pedidos(pg)) if x["id"] != oid); r = pg.evaluate("n => { state.cart = []; state.orderHistory = [{ id: n.id, items: n.lineItems.map(x => ({ prodId: x.productId, qty: x.quantity, label: x.label })) }]; reorderHistory(n.id); return state.cart.map(c => [c.variant, c.unitPrice, c.qty]); }", n); q = [[x["label"], x["unitPrice"], x["quantity"]] for x in n["lineItems"]]; check("comprar de novo mantém a porção (2 kg) e o preço dela", r == q, (r, q))
    # sair
    pg.evaluate("() => ddLogout()"); pg.wait_for_timeout(700); foto(pg, "saiu"); s = pg.evaluate("() => [FruviApi.token || '', localStorage.getItem('fruvi_jwt') || '', state.userName, state.userAddresses[0].street, (state.orderHistory || []).length]"); check("sair limpa nome, endereço e pedidos da tela", s[0] == "" and s[1] == "" and s[2] == "Visitante" and s[4] == 0 and "Rua de Teste" not in texto(pg), s)
    recarrega(pg); check("depois de sair, recarregar não traz a conta de volta", not pg.evaluate("() => FruviApi.token") and "Maria da Feira" not in texto(pg)); check("nenhum erro de programa na tela", not pg.erros, pg.erros[:3])
    br.close()
print(f"\n{total - len(fails)}/{total} no dia a dia do cliente"); sys.exit(1 if fails else 0)
