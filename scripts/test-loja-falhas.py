"""Fase 04F: a loja quando a internet ou o servidor falham. Nada pode duplicar pedido nem dizer "pago" sem o servidor confirmar.
Uso: python -X utf8 scripts/test-loja-falhas.py http://localhost:5191 [pasta-para-prints ou -] [a|b]   (só servidor local, pagamento simulado)"""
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
    global total; total += 1; print(("ok   " if ok else "ERRO ") + n + ("" if ok else f"  → {str(d)[:350]}"), flush=True)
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
    if "a" in PARTE:
        pg = loja(); compra(pg); l = lista(pedidos(pg)); check("compra normal com Pix cria um pedido e fica aguardando", len(l) == 1 and l[0]["paymentStatus"] == "pending" and not diz_pago(pg), (l, pg.evaluate("() => [avisos, state.payResult]"))); foto(pg, "pix-aguardando")
        notif = lambda: pg.evaluate("() => ddNotifs().map(n => n.title + ' ' + n.text).join(' | ')")
        n = notif(); check("notificação diz a etapa real (falta pagar)", "Falta pagar" in n and "a caminho" not in n, n)
        if l:
            api("POST", "/api/payments/dev/simulate", adm, {"orderId": l[0]["id"], "status": "approved"}); pg.wait_for_timeout(5500); check("só depois do servidor confirmar a tela diz pago", diz_pago(pg), pg.evaluate("() => [avisos, state.payResult]")); foto(pg, "pago")
            pg.wait_for_timeout(1200); n = notif(); check("pago e ainda não aceito: não diz que saiu para entrega", "Pedido recebido" in n and "saiu para entrega" not in n, n); pg.evaluate("() => { state.paySuccess = false; ddGo('notificacoes'); }"); pg.wait_for_timeout(500); foto(pg, "notificacoes")
        pg.context.close(); pg = loja(); compra(pg); l = lista(pedidos(pg))
        api("POST", "/api/payments/dev/simulate", adm, {"orderId": l[0]["id"], "status": "rejected"}); pg.wait_for_timeout(5500); a = pg.evaluate("() => avisos"); check("pagamento recusado: não diz pago e explica o motivo certo", not diz_pago(pg) and any("não foi aprovado" in x for x in a), a); foto(pg, "recusado")
        pg.context.close()
        pg = loja(); pg.context.set_offline(True); compra(pg, 3000); s = pg.evaluate("() => [state.cart.length, avisos]"); check("sem internet: sacola guardada e aviso claro", s[0] == 2 and s[1] and not diz_pago(pg), s); foto(pg, "sem-internet")
        pg.context.set_offline(False); pg.wait_for_timeout(2500); compra(pg, 3500); compra(pg, 3500) if not lista(pedidos(pg)) else None; l = lista(pedidos(pg)); check("internet voltou: finaliza e cria um só", len(l) == 1, (len(l), pg.evaluate("() => avisos"))); pg.context.close()
        # resposta perdida: o servidor grava, a resposta não chega
        pg = loja(); perdeu = []
        def perde(rota):
            if rota.request.method == "POST" and not perdeu: perdeu.append(rota.fetch().status); return rota.abort()
            return rota.fallback()
        pg.context.route("**/api/orders", perde); compra(pg, 3000); a = pg.evaluate("() => [state.cart.length, avisos]"); check("resposta perdida: não mente e guarda a sacola", perdeu and a[0] == 2 and any("Não recebemos" in x for x in a[1]) and not diz_pago(pg), (perdeu, a)); compra(pg, 3000)
        l = lista(pedidos(pg)); check("resposta perdida: tocar de novo não duplica", len(l) == 1, len(l)); pg.context.close()
        # dois toques seguidos e servidor lento
        pg = loja(); pg.context.route("**/api/orders", lambda r: (time.sleep(1.5), r.fallback())[1]); pg.evaluate("() => { placeOrder(); placeOrder(); placeOrder(); }"); pg.wait_for_timeout(5000); l = lista(pedidos(pg)); check("toque triplo com internet lenta cria um só", len(l) == 1, len(l)); pg.context.close()
    if "b" in PARTE:
        # servidor caiu
        pg = loja(); pg.context.route("**/api/orders", lambda r: r.fulfill(status=503, content_type="application/json", body='{"error":"fora do ar"}') if r.request.method == "POST" else r.fallback()); compra(pg); a = pg.evaluate("() => [state.cart.length, avisos]"); check("servidor fora do ar: sacola guardada, nada de pago", a[0] == 2 and a[1] and not diz_pago(pg) and not lista(pedidos(pg)), a); foto(pg, "servidor-fora"); pg.context.close()
        # preço mudou, produto saiu, acabou, cupom venceu, fora da área
        pg = loja(); ids = pg.evaluate("() => state.cart.map(c => c.prodId)"); todos = {p["id"]: p for p in api("GET", "/api/products", adm)}; p = todos[ids[0]]
        muda = lambda **k: api("POST", "/api/products", adm, {**{c: p.get(c) for c in ("id", "name", "category", "unit", "saleMode", "cost", "markupPct", "price", "stock", "imgKey", "active")}, "reason": "correcao", **k})
        pg.evaluate("() => { try { FruviApi.hubConn && FruviApi.hubConn.stop(); } catch {} }"); muda(price=round(p["price"] + 3, 2)); compra(pg, 3500); check("preço mudou na sacola: pergunta antes de cobrar o novo valor", any("O total mudou de" in f for f in pg.falas), (pg.falas, pg.evaluate("() => avisos"))); muda(); pg.context.close()
        pg = loja(); pg.evaluate("() => { try { FruviApi.hubConn && FruviApi.hubConn.stop(); } catch {} }"); muda(active=False); compra(pg, 3000); a = pg.evaluate("() => avisos"); check("produto saiu da loja: avisa e não compra", not lista(pedidos(pg)) and a, a); foto(pg, "produto-saiu"); muda(); pg.context.close()
        pg = loja(); pg.evaluate("() => { try { FruviApi.hubConn && FruviApi.hubConn.stop(); } catch {} }"); api("PATCH", f"/api/products/{p['id']}/stock", adm, {"quantity": 0}); compra(pg, 3000); a = pg.evaluate("() => avisos"); check("acabou o estoque: avisa e não compra", not lista(pedidos(pg)) and a, a); api("PATCH", f"/api/products/{p['id']}/stock", adm, {"quantity": None}); pg.context.close()
        # Pix vencido e pedido cancelado
        pg = loja(); compra(pg); l = lista(pedidos(pg)); api("POST", "/api/payments/dev/simulate", adm, {"orderId": l[0]["id"], "status": "expired"}); pg.wait_for_timeout(5500); st = lista(pedidos(pg))[0]["paymentStatus"]; check("Pix vencido: a tela não diz pago", not diz_pago(pg), st); foto(pg, "pix-vencido"); pg.context.close()
        # loja abre sem servidor nenhum
        cx = br.new_context(viewport={"width": 390, "height": 780}, service_workers="block"); cx.route("**/*", fora); cx.route("**/api/**", lambda r: r.abort()); pg = cx.new_page(); er = []; pg.on("pageerror", lambda e: er.append(str(e)[:150])); pg.goto(BASE + "/", wait_until="domcontentloaded"); pg.wait_for_timeout(3000); pg.get_by_text("Começar", exact=True).click(); pg.wait_for_timeout(1500); check("loja abre mesmo com o servidor mudo, e passa da entrada sem erro de programa", not er and pg.evaluate("() => state.tab !== 'onboarding' && document.body.innerText.length > 80"), (er, pg.evaluate("() => [state.tab, document.body.innerText.slice(0, 200)]"))); foto(pg, "servidor-mudo"); cx.close()
    br.close()
print(f"\n{total - len(fails)}/{total} na loja com falhas"); sys.exit(1 if fails else 0)
