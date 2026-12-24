"""Fase 04F: texto digitado por cliente ou equipe nunca pode virar programa na tela dos outros.
Uso: python -X utf8 scripts/test-texto-seguro.py http://localhost:5191 ["psql ..."]   (só servidor local, banco descartável)
Com o comando do banco, grava também código cru direto nas tabelas, como ficou de antes da limpeza existir (Fase 04G)."""
import json, subprocess, sys, uuid, urllib.request, urllib.error
from playwright.sync_api import sync_playwright
BASE = sys.argv[1].rstrip("/"); assert BASE.split("//")[1].split(":")[0] in ("localhost", "127.0.0.1"), "somente servidor local"
fails, total = [], 0
def api(m, p, t=None, b=None):
    r = urllib.request.Request(BASE + p, method=m, data=json.dumps(b).encode() if b is not None else None, headers={"Content-Type": "application/json", "X-Forwarded-For": "10.6.0.1", **({"Authorization": "Bearer " + t} if t else {})})
    try:
        with urllib.request.urlopen(r, timeout=60) as x: raw = x.read(); return json.loads(raw) if raw else {}
    except urllib.error.HTTPError as e: return {"erro": e.code, "corpo": e.read()[:200].decode("utf8", "ignore")}
def check(n, ok, d=""):
    global total; total += 1; print(("ok   " if ok else "ERRO ") + n + ("" if ok else f"  → {str(d)[:500]}"), flush=True); ok or fails.append(n)
X = lambda onde: f'<img src=x onerror="(window.marca=window.marca||[]).push(\'{onde}\')">'
adm = api("POST", "/api/auth/login", None, {"email": "rafael@fruvi.com.br", "password": "fruvi123"})["token"]; mail = f"txt-{uuid.uuid4().hex[:8]}@exemplo.test"
cli = api("POST", "/api/auth/register", None, {"name": X("nome"), "email": mail, "password": "Teste12345", "phone": "11999990000"})["token"]
api("POST", "/api/profile/addresses", cli, {"label": X("rotulo"), "street": "Rua " + X("rua"), "neighborhood": X("bairro"), "complement": X("compl"), "isDefault": True, "placeType": "casa"})
vaga = next({"deliveryDate": d["date"], "deliverySlot": s["id"]} for d in api("GET", "/api/delivery/availability")["days"] for s in d["slots"] if s["open"]); ps = [p for p in api("GET", "/api/products") if p["active"]][:2]
def pedido(): return api("POST", "/api/orders", cli, {"items": [{"productId": p["id"], "quantity": 2, "label": p["unit"], "note": X("obsitem")} for p in ps], "paymentMethod": "pix", "customerName": X("cliente"), "address": X("endereco"), "deliveryPlace": X("lugar"), "note": X("recado"), "requestKey": uuid.uuid4().hex, **vaga})
oid = pedido()["id"]; api("POST", f"/api/orders/{oid}/pay", cli, {"method": "pix"}); api("POST", "/api/payments/dev/simulate", adm, {"orderId": oid, "status": "approved"}); feito = pedido()["id"]; api("POST", f"/api/orders/{feito}/pay", cli, {"method": "pix"}); api("POST", "/api/payments/dev/simulate", adm, {"orderId": feito, "status": "approved"})
api("POST", f"/api/orders/{feito}/accept", adm); ls = api("GET", f"/api/finance/orders/{feito}", adm)["items"]; api("POST", f"/api/orders/{feito}/separation", adm, {"pickedItemIds": [l["lineId"] for l in ls], "complete": True}); api("POST", f"/api/orders/{feito}/dispatch", adm, {"confirmEarly": True}); api("POST", f"/api/orders/{feito}/deliver", adm)
print("avaliação:", str(api("POST", f"/api/orders/{feito}/review", cli, {"stars": 2, "tags": [X("tag")], "comment": X("avaliacao")}))[:90]); print("conversa:", str(api("POST", "/api/conversations/me/messages", cli, {"text": X("conversa"), "subject": X("assunto")}))[:90])
api("POST", "/api/finance/returns", adm, {"orderId": feito, "amount": 1, "note": X("devolucao"), "requestKey": uuid.uuid4().hex}); api("POST", "/api/purchasing/suppliers", adm, {"name": X("fornecedor"), "defaultDiscountPct": 10, "notes": X("notaforn")}); api("POST", "/api/finance/expenses", adm, {"description": X("despesa"), "category": "servidor", "amount": 5, "competence": "2026-12"})
p = next(x for x in api("GET", "/api/products", adm) if x["id"] == ps[0]["id"]); api("POST", "/api/products", adm, {**{k: p.get(k) for k in ("id", "category", "unit", "saleMode", "cost", "markupPct", "price", "stock", "imgKey", "active")}, "name": "Produto " + X("produto"), "note": X("notaprod"), "badge": X("selo"), "description": X("descricao"), "reason": "correcao"})
api("POST", "/api/campaigns", adm, {"id": "txt-camp", "eyebrow": X("chapeu"), "title": X("campanha"), "subtitle": X("subcamp"), "cta": X("botao"), "active": True, "discountPct": 5, "productIds": [ps[0]["id"]]}); api("POST", "/api/coupons", adm, {"code": "TXT10", "type": "pct", "value": 10, "minOrder": 0, "description": X("cupom"), "conditions": X("condcupom"), "expires": "2027-12-31", "reason": "campanha"})
PSQL = sys.argv[2].split() if len(sys.argv) > 2 else None
def banco(q): r = subprocess.run(PSQL + ["-v", "ON_ERROR_STOP=1"], input=q, capture_output=True, text=True, encoding="utf8"); assert r.returncode == 0, r.stderr[:400]; return r.stdout.split("\n")
if PSQL:
    antigos = {"Products": "Name Note Badge Description Supplier", "Campaigns": "Eyebrow Title Subtitle Cta", "Coupons": "Description Conditions", "DeliverySlots": "Name", "CatalogCategories": "Name", "ProductProfiles": "Presentation Variety Origin ShortDescription SupplierName",
        "Orders": "CustomerName Address DeliveryPlace ReceivedBy ReceivedWhere Note", "OrderLineItems": "ProductName Note", "OrderReviews": "TagsCsv Comment", "UserProfiles": "Name Phone", "UserAddresses": "Label Street Complement Neighborhood DropOff", "Conversations": "CustomerName Address IssueTag", "ChatMessages": "Text"}
    antes = {}
    for tab, cols in antigos.items():
        banco(f'UPDATE "{tab}" SET ' + ", ".join(f""""{c}" = '{X("antigo " + tab + "." + c).replace(chr(39), chr(39) * 2)}'""" for c in cols.split()))
        antes[tab] = banco(f'SELECT count(*) FROM "{tab}" WHERE ' + " AND ".join(f""""{c}" LIKE '%<img%'""" for c in cols.split()))[0]
    print("texto antigo gravado cru:", antes)
with sync_playwright() as pw:
    br = pw.chromium.launch(); vistas = {}
    def nova(w=1280):
        cx = br.new_context(viewport={"width": w, "height": 820}, service_workers="block"); g = cx.new_page(); g.set_default_timeout(25000); return g
    def olha(g, onde): g.wait_for_timeout(450); m = g.evaluate("() => { const m = [...new Set(window.marca || [])]; window.marca = []; return m; }"); m and vistas.setdefault(onde, []).extend(m)
    g = nova(); g.goto(BASE + "/painel", wait_until="domcontentloaded"); g.wait_for_function("window.FruviApi && FruviApi.login"); g.evaluate("() => FruviApi.login('rafael@fruvi.com.br', 'fruvi123')"); g.reload(wait_until="domcontentloaded"); g.wait_for_function("typeof osSetProdView === 'function' && FruviApi.token && state.products.length && (state.fxOrders || []).length"); olha(g, "painel início")
    for t in g.evaluate("() => OS_TABS.map(t => t.id)"):
        if t in ("finance", "compras", "gestao"): continue
        g.evaluate("t => setOsTab(t)", t); olha(g, "painel " + t)
        if t == "products": [(g.evaluate("v => osSetProdView(v)", v), olha(g, "painel produtos " + v)) for v in ("tabela", "vitrine", "inteligencia", "cadastro")]
        if t == "orders":
            for i in range(g.locator("[onclick*=fxOpen], [onclick*=OpenOrder], [onclick*=osSelectOrder]").count()): g.locator("[onclick*=fxOpen], [onclick*=OpenOrder], [onclick*=osSelectOrder]").nth(i).evaluate("e => e.click()"); olha(g, "painel pedido aberto")
    for url in ("/financeiro/?solo=1", "/compras/?solo=1", "/gestao/?solo=1"):
        g.goto(BASE + url, wait_until="domcontentloaded"); g.wait_for_timeout(1200); olha(g, url); q = "() => [...document.querySelectorAll('nav button, nav a, .tabs button, [role=tab]')].filter(b => b.offsetWidth && !(b.href && !b.href.includes('#')))"
        for i in range(min(g.evaluate(q + ".length"), 14)):
            try: g.evaluate("i => { (" + q + ")()[i].click(); }", i)
            except Exception: break
            olha(g, f"{url} aba {i}")
    g.context.close()
    g = nova(390); g.goto(BASE + "/equipe/", wait_until="domcontentloaded"); g.evaluate("t => localStorage.setItem('fruvi_equipe_jwt', t)", adm); g.reload(wait_until="domcontentloaded"); g.wait_for_function("typeof D !== 'undefined' && D && D.products"); olha(g, "equipe início")
    for a, s in (("pedidos", ""), ("precos", ""), ("mais", ""), ("mais", "clientes"), ("mais", "conversas"), ("mais", "promos"), ("mais", "promocoes"), ("mais", "acessos")): g.evaluate("([a, s]) => { ir(a, s); if (s === 'clientes') carregarClientes().then(desenhar); }", [a, s]); olha(g, f"equipe {a} {s}")
    for o in (oid, feito): g.evaluate("i => folhaPedido(D.orders.find(p => p.id === i))", o); olha(g, "equipe pedido")
    g.evaluate("i => folhaProduto(D.products.find(p => p.id === i))", ps[0]["id"]); olha(g, "equipe produto"); g.context.close()
    for logado in (False, True):
        g = nova(390); g.goto(BASE + "/", wait_until="domcontentloaded"); g.wait_for_function("window.FruviApi && FruviApi.connected && state.products.length")
        if logado: g.evaluate("e => FruviApi.login(e, 'Teste12345')", mail); g.reload(wait_until="domcontentloaded"); g.wait_for_function("FruviApi.connected && FruviApi.token && state.products.length")
        olha(g, "loja início")
        for t in ("home", "busca", "lista", "sacola", "perfil", "pedidos", "rastreio", "notificacoes", "enderecos", "dados", "chat", "gostei", "checkout"): g.evaluate("t => { try { if (t === 'sacola' && !state.cart.length) addQuickProduct(state.products[0].id); ddGo(t); } catch {} }", t); olha(g, f"loja {t}{' com conta' if logado else ''}")
        g.evaluate("i => { try { openProductSheet(i); } catch {} }", ps[0]["id"]); olha(g, "loja produto"); g.evaluate("() => { try { ddOpenCoupons(); } catch {} }"); olha(g, "loja cupons"); g.context.close()
    br.close()
do_cliente = {"nome", "rotulo", "rua", "bairro", "compl", "obsitem", "cliente", "endereco", "lugar", "recado", "tag", "avaliacao", "conversa", "assunto"}
check("texto de cliente não vira programa em nenhuma tela", not any(set(m) & do_cliente for m in vistas.values()), {k: sorted(set(m) & do_cliente) for k, m in vistas.items() if set(m) & do_cliente})
check("texto da equipe não vira programa em nenhuma tela", not any(set(m) - do_cliente for m in vistas.values()), {k: sorted(set(m) - do_cliente) for k, m in vistas.items() if set(m) - do_cliente})
if PSQL:
    depois = {tab: banco(f'SELECT count(*) FROM "{tab}" WHERE ' + " AND ".join(f""""{c}" LIKE '%<img%'""" for c in cols.split()))[0] for tab, cols in antigos.items()}
    check("ver as telas não reescreveu o histórico", depois == antes, (antes, depois))
print(f"\n{total - len(fails)}/{total} no texto seguro"); sys.exit(1 if fails else 0)
