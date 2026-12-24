"""Cliques de verdade nas telas da inteligência comercial, contra um banco de LABORATÓRIO já semeado.
Uso: python -X utf8 scripts/test-inteligencia-telas.py http://localhost:5271"""
import json, sys, urllib.request
from playwright.sync_api import sync_playwright
BASE = sys.argv[1]
assert ":5080" not in BASE, "a porta 5080 não é de teste"
def api(m, p, b=None):
    r = urllib.request.Request(BASE + p, method=m, data=json.dumps(b).encode() if b is not None else None, headers={"Content-Type": "application/json", **({"Authorization": "Bearer " + TK} if TK else {})})
    with urllib.request.urlopen(r, timeout=60) as x: return json.loads(x.read())
TK = None; TK = api("POST", "/api/auth/login", {"email": "rafael@fruvi.com.br", "password": "fruvi123"})["token"]
I = "/api/pricing/intelligence"; certos = 0; erros = []
def ok(c, nome):
    global certos
    if c: certos += 1
    else: erros.append(nome); print("FALHOU", nome)
def brl(v): return "R$ " + f"{v:,.2f}".replace(",", "x").replace(".", ",").replace("x", ".")
precos = lambda: {p["id"]: p["price"] for p in api("GET", "/api/products")}
antes = precos()
with sync_playwright() as pw:
    pg = pw.chromium.launch().new_page(viewport={"width": 1360, "height": 900}); pg.set_default_timeout(20000); prog = []
    pg.on("pageerror", lambda e: prog.append(str(e)[:160])); pg.on("response", lambda r: r.status >= 500 and prog.append(f"{r.status} {r.url}"))
    pg.goto(BASE + "/painel", wait_until="domcontentloaded"); pg.evaluate("t => localStorage.setItem('fruvi_jwt_painel', t)", TK); pg.reload(wait_until="domcontentloaded")
    pg.wait_for_function("typeof osSetProdView === 'function' && window.FruviApi?.token && state.products.length > 0")
    pg.evaluate("() => { setOsTab('products'); osSetProdView('inteligencia'); }"); pg.wait_for_function("window.FruviPrecos")
    pronto = lambda: (pg.wait_for_function("document.querySelector('.iq') && !document.querySelector('.iq [aria-busy]')"), pg.wait_for_timeout(200))
    aba = lambda n: (pg.locator(".lg-seg-btn", has_text=n).first.click(), pronto())
    txt = lambda s=".iq": pg.locator(s).first.inner_text().replace("\xa0", " ")
    # radar: decidir some da lista, aparece em decididas, reabrir volta
    aba("Radar"); r = api("GET", I + "/radar"); ok(str(len(r["open"])) in txt(".iq-bar"), "radar mostra quantas estão abertas")
    alvo = r["open"][0]["item"]; ok(alvo["product"] in txt(".iq-op") and alvo["diagnosis"] in txt(".iq-op"), "primeiro cartão é o primeiro do servidor")
    pg.locator(".iq-op").first.get_by_role("button", name="Decidir").click(); pg.get_by_role("radio", name="Recusar").click(); pg.get_by_role("button", name="Guardar").click(); pg.wait_for_selector("#iqModal .iq-msg.bad")
    ok("motivo" in txt("#iqModal").lower(), "recusar sem motivo é barrado")
    pg.fill("#iqWhy", "teste de tela"); pg.get_by_role("button", name="Guardar").click(); pg.wait_for_function("!document.querySelector('#iqModal [role=dialog]')"); pg.wait_for_timeout(2500); pronto()
    n = api("GET", I + "/radar"); ok(all(o["item"]["key"] != alvo["key"] for o in n["open"]) and str(len(n["open"])) in txt(".iq-bar"), "recusada sai da lista")
    pg.locator(".iq-bar button", has_text="Já decididas").click(); pronto(); ok("teste de tela" in txt(".iq-list"), "decisão aparece com o motivo")
    pg.get_by_role("button", name="Reabrir").first.click(); pg.wait_for_timeout(3000); ok(any(o["item"]["key"] == alvo["key"] for o in api("GET", I + "/radar")["open"]), "reaberta volta ao radar")
    pg.locator(".iq-bar button", has_text="Abertas").click(); pronto()
    # mercado: número da tela = servidor
    aba("Mercado"); m = next(x for x in api("GET", I + "/market")["rows"] if x["reading"]["key"] == "aligned"); pg.fill("#iqBusca", m["name"]); pg.wait_for_timeout(700)
    linha = pg.locator(".iq-mrow").filter(has=pg.get_by_text(m["name"], exact=True)).first; t = linha.inner_text().replace("\xa0", " "); ok(brl(m["price"]) in t and brl(m["market"]["median"]) in t and "Alinhado" in t, "comparação igual ao servidor"); linha.click(); pg.wait_for_timeout(300)
    ok(pg.locator(".iq-more .iq-g").count() == len(m["market"]["items"]), "todas as lojas com o grau"); ok(pg.locator("#iqBusca").input_value() == m["name"], "a busca não se perde ao abrir")
    pg.locator("summary", has_text="Colunas").click(); pg.locator(".iq-cols label", has_text="Preço mínimo").click(); pg.wait_for_timeout(300); ok("Preço mínimo" in linha.inner_text(), "coluna escolhida aparece"); pg.evaluate("localStorage.removeItem('fruvi_iq_cols')")
    # pedir pesquisa leva o produto para a central que já existe
    pg.locator(".iq-more").get_by_role("button", name="Pedir pesquisa").click(); pg.wait_for_selector(".pq-nav"); pg.wait_for_timeout(1200); pg.screenshot(path=sys.argv[2]) if len(sys.argv) > 2 else None; ok("1" in pg.locator(".pq").first.inner_text() and pg.evaluate("document.querySelectorAll('.pq input:checked').length") >= 1, "pesquisa nova já com o produto marcado")
    # compra
    aba("Compra"); b = api("GET", I + "/buying"); ok(brl(b["savingInPeriod"]) in txt(".iq-kpis"), "economia possível igual ao servidor")
    x = next(x for x in b["rows"] if x["reading"]["negotiate"] > 0); pg.fill("#iqBusca", x["name"]); pg.wait_for_timeout(700); t = pg.locator(".iq-mrow").filter(has=pg.get_by_text(x["name"], exact=True)).first.inner_text().replace("\xa0", " "); ok(brl(x["reading"]["maxCost"]) in t and brl(x["reading"]["negotiate"]) in t, "quanto pagar e quanto pedir"); pg.fill("#iqBusca", ""); pg.wait_for_timeout(500)
    # simulador: resultado da tela = mesma simulação pedida direto
    aba("Simulador"); pre = api("GET", I + "/strategies/presets")["presets"]; pg.fill("#iqS0surchargePct", "50"); pg.get_by_role("button", name="Simular", exact=True).click(); pg.wait_for_selector("#iqResult table"); pre[0]["surchargePct"] = 50
    s = api("POST", I + "/strategies/simulate", {"scope": {"kind": "all"}, "scenarios": pre, "details": True})["results"]; t = txt("#iqResult table"); ok(all(brl(q["after"]["contribution"]) in t for q in s), "os quatro cenários iguais ao servidor")
    ok(all((("+" if q["impact"] > 0 else "") + brl(q["impact"]).replace("R$ -", "-R$ ")) in t for q in s), "diferença de cada cenário")
    pg.locator("#iqResult thead button").nth(2).click(); pg.wait_for_timeout(400); ok(pre[2]["name"] in pg.locator("#iqResult table.prod caption").inner_text(), "trocar de cenário troca a lista")
    pg.evaluate("() => { const e = document.getElementById('iqKind'); e.value = 'products'; e.dispatchEvent(new Event('change')); }"); pg.wait_for_timeout(300); pg.get_by_role("button", name="Simular", exact=True).click(); pg.wait_for_timeout(500); ok("Escolha pelo menos um produto" in txt(), "sem produto escolhido avisa")
    pg.get_by_role("button", name="Escolher…").click(); pg.fill("#iqPq", "batata"); pg.locator(".iq-picks label:visible").first.click(); pg.get_by_role("button", name="Pronto").click(); pg.get_by_role("button", name="Simular", exact=True).click(); pg.wait_for_function("document.querySelector('#iqResult caption')?.textContent.startsWith('1 produtos')"); ok(True, "simula só o escolhido")
    # curva e pedidos
    aba("Curva ABC"); a = api("GET", I + "/abc?range=30d&criterion=contribution")["curves"][0]; ok(brl(a["total"]) in txt(), "total da curva"); pg.locator(".iq-abc").first.click(); pg.wait_for_selector("#iqModal .iq-lb"); q = api("GET", f"{I}/abc/orders?productId={a['rows'][0]['productId']}&range=30d"); ok(f"{q['total']} pedidos" in txt("#iqModal main"), "abre os pedidos do produto")
    pg.locator("#iqModal .iq-lb").first.click(); pg.wait_for_timeout(900); ok(pg.evaluate("!!state.osDrawer && !document.querySelector('#iqModal [role=dialog]')"), "abre o pedido"); pg.evaluate("() => { state.osDrawer = null; renderOsDrawer(); }")
    aba("Sacola"); c = api("GET", I + "/basket?range=30d"); ok(c["pairs"][0]["nameA"] in txt(".iq-op") and "Não prova" in txt(), "pares com o aviso")
    # faixas: guarda e recusa fora de ordem
    c0 = api("GET", I + "/settings"); pg.locator(".lg-seg-btn", has_text="Mercado").first.click(); pg.locator(".lg-seg-btn", has_text="Comparação").click(); pronto(); pg.get_by_role("button", name="Faixas").click(); pg.wait_for_selector("#iqB0"); pg.fill("#iqB0", "20"); pg.get_by_role("button", name="Guardar").click(); pg.wait_for_selector("#iqModal .iq-msg.bad"); ok(api("GET", I + "/settings")["version"] == c0["version"], "faixa fora de ordem não grava")
    pg.fill("#iqB0", "-14"); pg.get_by_role("button", name="Guardar").click(); pg.wait_for_function("!document.querySelector('#iqModal [role=dialog]')"); c1 = api("GET", I + "/settings"); ok(c1["bands"][0] == -14 and c1["version"] == c0["version"] + 1, "faixa nova gravada")
    api("PATCH", I + "/settings", {"version": c1["version"], "marketBands": c0["marketBands"] or ""})
    # teclado
    pg.get_by_role("button", name="Palavras").click(); ok(pg.locator(".iq-dl dt").count() == 14, "14 palavras explicadas"); pg.keyboard.press("Tab"); ok(pg.evaluate("!!document.activeElement.closest('#iqModal')"), "o teclado fica na janela"); pg.keyboard.press("Escape"); ok(pg.locator("#iqModal [role=dialog]").count() == 0, "Esc fecha")
    pg.get_by_role("button", name="Perguntas").click(); pg.wait_for_selector(".iq-qs button"); ok(pg.locator(".iq-qs button").count() == 20, "20 perguntas"); ok(not prog, f"sem erro de programa {prog}")
ok(precos() == antes, "nenhum preço da loja mudou")
print(f"\n{certos}/{certos + len(erros)} certos"); sys.exit(1 if erros else 0)
