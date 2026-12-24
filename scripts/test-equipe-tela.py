"""Fase 04F: o app da equipe pela tela (toques de verdade): pedido do aceite à entrega, recusa, preço individual e em lote.
Confere que a loja recebe a mudança e que nada de custo quebrado, fornecedor ou contagem se perde.
Uso: python -X utf8 scripts/test-equipe-tela.py http://localhost:5191 [pasta-para-prints ou -]   (só servidor local, banco descartável)"""
import json, os, re, sys, time, uuid, urllib.request, urllib.error
from playwright.sync_api import sync_playwright
BASE = sys.argv[1].rstrip("/"); OUT = sys.argv[2] if len(sys.argv) > 2 and sys.argv[2] != "-" else None
assert BASE.split("//")[1].split(":")[0] in ("localhost", "127.0.0.1"), "somente servidor local"
fails, total = [], 0
def api(m, p, t=None, b=None):
    # contas demais por minuto: o servidor segura, o teste espera a vez
    for _ in range(14):
        r = chama(m, p, t, b)
        if not (isinstance(r, dict) and r.get("erro") == 429): break
        time.sleep(5)
    return r
def chama(m, p, t=None, b=None):
    r = urllib.request.Request(BASE + p, method=m, data=json.dumps(b).encode() if b is not None else None, headers={"Content-Type": "application/json", "X-Forwarded-For": "10.9.0.1"})
    if t: r.add_header("Authorization", "Bearer " + t)
    try:
        with urllib.request.urlopen(r, timeout=60) as x: raw = x.read(); return json.loads(raw) if raw else {}
    except urllib.error.HTTPError as e: return {"erro": e.code, "corpo": e.read()[:300].decode("utf8", "ignore")}
def check(n, ok, d=""):
    global total; total += 1; print(("ok   " if ok else "ERRO ") + n + ("" if ok else f"  → {str(d)[:400]}"), flush=True)
    if not ok: fails.append(n)
adm = api("POST", "/api/auth/login", None, {"email": "rafael@fruvi.com.br", "password": "fruvi123"})["token"]
for h in api("GET", "/api/delivery/availability")["days"][0]["slots"]: api("POST", "/api/delivery/slots", adm, {"id": h["id"], "label": h["label"], "capacity": 500})
vaga = next({"deliveryDate": d["date"], "deliverySlot": s["id"]} for d in api("GET", "/api/delivery/availability")["days"] for s in d["slots"] if s["open"])
prod = lambda i: next(p for p in api("GET", "/api/products", adm) if p["id"] == i); loja = lambda i: next((p for p in api("GET", "/api/products") if p["id"] == i), None)
def conta(nome): return api("POST", "/api/auth/register", None, {"name": nome, "email": f"eq-{uuid.uuid4().hex[:8]}@exemplo.test", "password": "Teste12345", "phone": "11999990000"})
def pedido(nome, metodo="pix"):
    t = conta(nome)["token"]; ps = [p for p in api("GET", "/api/products") if p["active"]][:2]
    o = api("POST", "/api/orders", t, {"items": [{"productId": p["id"], "quantity": 3, "label": p["unit"]} for p in ps], "paymentMethod": metodo, "customerName": nome, "requestKey": uuid.uuid4().hex, **vaga}); assert "id" in o, o
    if metodo == "pix": api("POST", f"/api/orders/{o['id']}/pay", t, {"method": "pix"}); api("POST", "/api/payments/dev/simulate", adm, {"orderId": o["id"], "status": "approved"})
    return o["id"], t
def papel(role):
    u = conta(role); m = api("GET", "/api/auth/me", u["token"]); uid = m.get("id") or m.get("userId") or u["user"]["id"]; mail = u["user"]["email"]
    api("POST", "/api/team/request", None, {"name": role, "email": mail, "password": "Teste12345"}); api("POST", f"/api/team/requests/{uid}", adm, {"approve": True}); api("PUT", f"/api/staff/members/{uid}", adm, {"role": role, "active": True, "reason": "teste"})
    return api("POST", "/api/auth/login", None, {"email": mail, "password": "Teste12345"})["token"]
with sync_playwright() as pw:
    br = pw.chromium.launch()
    def abre(token):
        # 240 chamadas por minuto por endereço: passando disso o servidor segura até virar o minuto, e o teste todo sai de um endereço só
        cx = br.new_context(viewport={"width": 390, "height": 844}, locale="pt-BR", service_workers="block"); pg = cx.new_page(); pg.set_default_timeout(12000); pg.erros = []; pg.on("pageerror", lambda e: pg.erros.append(str(e)[:150]))
        pg.goto(BASE + "/equipe/", wait_until="domcontentloaded"); pg.evaluate("t => localStorage.setItem('fruvi_equipe_jwt', t)", token); pg.reload(wait_until="domcontentloaded"); pg.wait_for_function("typeof D !== 'undefined' && D && D.products", timeout=70000); pg.wait_for_timeout(500); return pg
    foto = lambda pg, n: OUT and (os.makedirs(OUT, exist_ok=True), pg.screenshot(path=f"{OUT}/{n}.jpg", type="jpeg", quality=60))
    def toca(pg, sel):
        pg.locator(sel).first.click(); pg.wait_for_timeout(900)
        if pg.locator("#motivo [data-m=correcao]").count(): pg.locator("#motivo [data-m=correcao]").click(); pg.wait_for_timeout(900)
    a, _ = pedido("Ana Teste"); b, _ = pedido("Beto Teste"); pg = abre(adm)
    etapa = lambda i: next(o for o in api("GET", "/api/orders", adm) if o["id"] == i)["stage"]
    abrir = lambda i: (pg.evaluate("i => folhaPedido(D.orders.find(p => p.id === i))", i), pg.wait_for_timeout(400))
    abrir(a); foto(pg, "pedido-novo"); toca(pg, "#avanca"); check("aceitar o pedido", etapa(a) == -1, etapa(a))
    abrir(a); toca(pg, "#avanca"); check("não deixa concluir sem marcar os itens", etapa(a) in (-1, 0), etapa(a))
    n = pg.locator("#folha [data-item]").count(); [(pg.locator("#folha [data-item]").nth(i).click(), pg.wait_for_timeout(350)) for i in range(n)]
    pg.reload(wait_until="domcontentloaded"); pg.wait_for_function("typeof D !== 'undefined' && D && D.products"); pg.wait_for_timeout(500); abrir(a); check("separação continua de onde parou depois de recarregar", pg.locator("#folha [data-item].ok").count() == n, n); foto(pg, "separando")
    toca(pg, "#avanca"); check("separação concluída", etapa(a) == 1, etapa(a)); abrir(a); toca(pg, "#avanca")
    if etapa(a) == 1: check("sair antes do dia pede confirmação", "antes do dia" in pg.locator("#avanca").inner_text(), pg.locator("#avanca").inner_text()); toca(pg, "#avanca")
    check("saiu para entrega", etapa(a) == 2, etapa(a)); abrir(a); toca(pg, "#avanca"); check("entregue", etapa(a) == 3, etapa(a))
    # internet lenta: marca tudo e conclui na hora; o salvamento atrasado não pode devolver o pedido para a separação
    lento, _ = pedido("Caio Teste"); api("POST", f"/api/orders/{lento}/accept", adm); pg.reload(wait_until="domcontentloaded"); pg.wait_for_function("typeof D !== 'undefined' && D && D.products"); pg.wait_for_timeout(500)
    pg.evaluate("() => { const f = window.fetch; window.fetch = (u, o) => /complete.{2}false/.test(o?.body || '') ? new Promise(ok => setTimeout(ok, 1500)).then(() => f(u, o)) : f(u, o); }")
    abrir(lento); [pg.locator("#folha [data-item]").nth(i).click() for i in range(pg.locator("#folha [data-item]").count())]; pg.locator("#avanca").click(); pg.wait_for_timeout(5500); check("concluir com internet lenta não volta para a separação", etapa(lento) == 1, etapa(lento))
    pg.reload(wait_until="domcontentloaded"); pg.wait_for_function("typeof D !== 'undefined' && D && D.products"); pg.wait_for_timeout(500)
    abrir(b); toca(pg, "#recusa"); foto(pg, "recusa"); ms = pg.locator("#motivos [data-motivo], #folha [data-motivo]"); ms.count() and (ms.first.click(), pg.wait_for_timeout(1200)); check("recusar com motivo", etapa(b) == -3, (etapa(b), pg.locator("#folha").inner_text()[-300:]))
    # preço: custo quebrado de verdade (caixa dividida) não pode ser arredondado por quem só mudou outra coisa
    ids = [p["id"] for p in api("GET", "/api/products", adm) if p["active"]][5:9]; x, y, z, w = ids
    for i in ids:
        p = prod(i); r = api("PATCH", f"/api/products/{i}", adm, {"cost": 3.3333, "price": 6.99, "markupPct": 110, "reason": "correcao"}); assert "erro" not in r, r
    antes = {i: prod(i) for i in ids}; check("o servidor guarda custo quebrado", antes[x]["cost"] == 3.3333, antes[x]["cost"]); pg.close(); pg = abre(adm)
    folha = lambda i: (pg.evaluate("i => folhaProduto(D.products.find(p => p.id === i))", i), pg.wait_for_timeout(400))
    folha(x); foto(pg, "preco"); pg.fill("#fq", "12"); toca(pg, "#fs"); d = prod(x); check("mudar só a quantidade não toca custo nem preço", (d["cost"], d["price"], d["stockMilli"] / 1000) == (3.3333, 6.99, 12), (d["cost"], d["price"], d["stockMilli"] / 1000))
    folha(y); pg.fill("#fp", "7,49"); toca(pg, "#fs"); d = prod(y); check("mudar só o preço mantém o custo quebrado", (d["cost"], d["price"]) == (3.3333, 7.49), (d["cost"], d["price"])); check("a loja recebeu o preço novo", loja(y)["price"] == 7.49, loja(y)["price"]); check("a loja não recebe custo", "cost" not in loja(y) or not loja(y)["cost"], loja(y).get("cost"))
    pg.evaluate("() => { ir('precos'); ed.lote = true; desenhar(); }"); pg.wait_for_timeout(400); pg.locator(f'[data-lp="{z}"]').fill("8,25"); pg.locator(f'[data-lp="{w}"]').fill("9,10"); pg.locator(f'[data-lp="{w}"]').blur(); pg.wait_for_timeout(300); foto(pg, "lote"); toca(pg, "[data-salvar]"); pg.wait_for_timeout(900); dz, dw = prod(z), prod(w)
    check("lote grava os dois e mantém o custo", (dz["price"], dw["price"], dz["cost"], dw["cost"]) == (8.25, 9.1, 3.3333, 3.3333), (dz["price"], dw["price"], dz["cost"], dw["cost"]))
    fixos = lambda p: {k: v for k, v in p.items() if k not in ("price", "markupPct", "stockMilli", "trackStock", "stock", "unitProfit", "marginPct", "customImageUrl", "updatedAtUtc", "maxOffPct", "version") and not k.lower().endswith("atutc")}
    mud = {i: {k: (v, prod(i).get(k)) for k, v in fixos(antes[i]).items() if prod(i).get(k) != v} for i in ids}; check("nenhum outro dado do produto mudou", not any(mud.values()), mud)
    # o caminho antigo da foto manda o cadastro inteiro: não pode apagar os campos novos
    p0 = prod(x); corpo = pg.evaluate("p => dadosDoProduto(p)", p0); r = api("POST", "/api/products", adm, {**corpo, "reason": "correcao"}); p1 = prod(x); dif = {k: (v, p1.get(k)) for k, v in p0.items() if p1.get(k) != v and not k.lower().endswith("atutc")}; check("regravar pelo caminho da foto não apaga nada", "erro" not in r and not dif, (r if "erro" in r else "", dif))
    folha(x); toca(pg, "#fa"); toca(pg, "#fs"); check("desligar tira da loja", not (loja(x) or {}).get("active"), loja(x)); check("sem erro de programa na tela", not pg.erros, pg.erros); pg.close()
    # painel e financeiro enxergam o mesmo preço
    check("a tabela de preços do painel vê o mesmo valor", prod(y)["price"] == 7.49)
    for role, ve_custo in (("operator", False), ("support", False), ("finance", True)):
        try: t = papel(role); pg = abre(t)
        except Exception as e: check(f"{role} abre o app", False, e); continue
        r = pg.evaluate("() => ({ custo: D.products.some(p => p.cost > 0), texto: document.body.innerText.slice(0, 300) })"); foto(pg, "papel-" + role); check(f"{role}: abre e {'vê' if ve_custo else 'não recebe'} custo", r["custo"] == ve_custo and not pg.erros, (r, pg.erros))
        if not ve_custo:
            pr = prod(z)["price"]; pg.evaluate("() => ir('precos')"); pg.wait_for_timeout(400); q = pg.locator("[data-prod], [data-lote]").count()
            if pg.locator(f'[data-prod="{z}"]').count():
                pg.locator(f'[data-prod="{z}"]').click(); pg.wait_for_timeout(400); foto(pg, "preco-" + role)
                if pg.locator("#fp").count(): pg.fill("#fp", "1,00"); toca(pg, "#fs")
            check(f"{role}: não consegue mudar preço pela tela", prod(z)["price"] == pr and prod(z)["cost"] == 3.3333, (prod(z)["price"], prod(z)["cost"]))
            print(f"     ({role}: {q} botões de preço na tela)")
        pg.close()
    br.close()
print(f"\n{total - len(fails)}/{total} no app da equipe pela tela"); sys.exit(1 if fails else 0)
