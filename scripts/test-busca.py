"""Busca que entende: apelido, erro de escrita, ocasião, lista e o que a loja não vende. Confere também que o que já achava continua achando.
Uso: python -X utf8 scripts/test-busca.py http://localhost:5191 [pasta-para-prints ou -]   (só servidor local)"""
import json, os, sys, uuid, urllib.request
from playwright.sync_api import sync_playwright
BASE = sys.argv[1].rstrip("/"); OUT = sys.argv[2] if len(sys.argv) > 2 and sys.argv[2] != "-" else None
assert BASE.split("//")[1].split(":")[0] in ("localhost", "127.0.0.1"), "somente servidor local"
fails, total = [], 0
def check(n, ok, d=""):
    global total; total += 1; print(("ok   " if ok else "ERRO ") + n + ("" if ok else f"  → {str(d)[:300]}"), flush=True)
    if not ok: fails.append(n)
def api(p, b, t=None):
    r = urllib.request.Request(BASE + p, method="POST", data=json.dumps(b).encode(), headers={"Content-Type": "application/json"})
    if t: r.add_header("Authorization", "Bearer " + t)
    with urllib.request.urlopen(r, timeout=60) as x: return json.loads(x.read() or b"{}")
# busca → (como começa o primeiro nome, pedaço da frase de cima)
CASOS = {
    # apelido
    "aipim": "Mandioca", "macaxeira": "Mandioca", "bergamota": "Mexerica", "batata baroa": "Mandioquinha", "jerimum": "Abóbora", "salsinha": "Salsa", "pimentão vermelho": "Pimentão Colorido",
    # jeito de escrever
    "xuxu": "Chuchu", "beringela": "Berinjela", "sebola": "Cebola", "senoura": "Cenoura", "kiabo": "Quiabo", "mornago": "Morango", "mamao formoza": "Mamão Formosa", "repolio": "Repolho", "BANANNA": "Banana",
    # quantidade e palavra solta
    "batata 5kg": "Batata", "caixa de tomate": "Tomate", "quero 3 abacaxis": "Abacaxi", "1,5 kg de cenoura": "Cenoura",
    # ocasião
    "churrasco": "Tomate", "sopa": "Mandioquinha", "vinagrete": "Tomate", "papinha": "Mamão", "bolo de cenoura": "Cenoura", "suco de laranja": "Laranja", "natal": "Uva", "verdura": "Acelga",
    # o mais procurado vem primeiro
    "pera": "Pera", "batata": "Batata", "alface": "Alface", "prata": "Banana Prata", "alho": "Alho",
    # digitando, a loja já mostra (sem dizer que não tem)
    "sal": "Sal", "chur": "Tomate",
}
FALTA = {"abacate": 1, "cereja": 1, "maçã verde": 1, "limão siciliano": 1, "orgânico": 1, "carvão": 0, "grão de bico": 0}
VAZIO = ["xyzabc", "<b>oi</b>", "papel higiênico", "de", "5kg", "   ", "'\"><img src=x onerror=window.furou=1>"]
with sync_playwright() as pw:
    br = pw.chromium.launch(); cx = br.new_context(viewport={"width": 390, "height": 780}, locale="pt-BR", service_workers="block"); pg = cx.new_page(); erros = []; pg.on("pageerror", lambda e: erros.append(str(e)[:200]))
    conta = f"bus-{uuid.uuid4().hex[:8]}@exemplo.test"; t = api("/api/auth/register", {"name": "Cliente Teste", "email": conta, "password": "Teste12345", "phone": "11999990000"})["token"]
    api("/api/profile/addresses", {"label": "Casa", "street": "Rua de Teste, 100", "neighborhood": "Centro", "city": "Jundiaí", "isDefault": True, "placeType": "casa"}, t)
    pronta = lambda: pg.wait_for_function("window.FruviApi && FruviApi.connected && state.products.length && (state.categories || []).length")
    pg.goto(BASE + "/", wait_until="domcontentloaded"); pronta(); pg.evaluate("e => FruviApi.login(e, 'Teste12345')", conta); pg.reload(wait_until="domcontentloaded"); pronta(); pg.wait_for_timeout(1200)
    acha = lambda q: pg.evaluate("q => { const r = ddSearch(q); return { n: r.items.map(p => p.name), nota: r.nota, falta: r.falta }; }", q)
    for q, nome in CASOS.items():
        r = acha(q); check(f"“{q}” → {nome}", r["n"] and r["n"][0].startswith(nome) and not r["falta"], r)
    for q, tem in FALTA.items():
        r = acha(q); check(f"“{q}”: diz que não tem" + (" e mostra parecidos" if tem else ""), "Não temos" in r["nota"] and r["falta"] and bool(r["n"]) == bool(tem), r)
    for q in VAZIO: r = acha(q); check(f"{q!r}: não inventa resultado", not r["n"], r)
    r = acha("banana, tomate e sebola"); check("lista traz os três produtos", all(any(x.startswith(p) for x in r["n"]) for p in ("Banana", "Tomate", "Cebola")) and not r["nota"], r)
    r = acha("banana, abacate, picanha"); check("lista diz o que faltou, como a pessoa escreveu", "abacate, picanha" in r["nota"] and r["n"][0].startswith("Banana"), r)
    r = acha("mel"); check("“mel” no meio da digitação já mostra melancia e melão", "Melancia" in r["n"] and not r["nota"], r)
    r = acha("diabetes"); check("saúde: não promete tratamento", "não dá orientação de saúde" in r["nota"] and r["n"], r)
    r = pg.evaluate("() => getActiveProducts().filter(p => ddSearchResults(p.name)[0]?.id !== p.id).map(p => p.name)"); check("todo produto se acha pelo próprio nome, em primeiro", not r, r)
    r = pg.evaluate("() => { const a = new Set(state.products.map(p => p.id)); return [...new Set([DD_OCASIAO, DD_SO, DD_SEM].flatMap(m => [...m.values()].flat()).concat(DD_SAUDAVEIS))].filter(i => !a.has(i)); }"); r = [i for i in r if i not in ("inhame", "uva-niagara", "oregano-fresco", "caju", "pessego", "uva-crimson", "goiaba-branca")]; check("ocasiões só citam produto do catálogo (ou cadastrado pela equipe)", not r, r)
    r = pg.evaluate("() => { const a = state.products.find(p => p.active), n = a.name; a.name = 'Abacate Avocado'; const x = ddSearch('abacate'); a.name = n; return [x.nota, x.items.length]; }"); check("cadastrou abacate, a loja para de dizer que não tem", r == ["", 1], r)
    r = pg.evaluate("() => { const l = ddSearchResults('churrasco'), p = l[0]; p.active = false; const x = ddSearchResults('churrasco'); p.active = true; return [l.length - x.length, x.includes(p)]; }"); check("produto pausado some da ocasião", r == [1, False], r)
    # pela tela, digitando de verdade
    envios = []; pg.on("request", lambda q: envios.append(q.post_data) if "event" in q.url.lower() and q.method == "POST" else None)
    pg.evaluate("() => { document.querySelectorAll('.fixed.inset-0').forEach(x => x.remove()); FruviCollect.setConsent(true); ddGo('busca'); }"); pg.wait_for_timeout(500)
    campo = pg.locator("#fruviSearchInput").locator("visible=true").first
    for q, frase in (("aipim", "2 resultados"), ("churrasco", "resultados para"), ("abacate", "Não temos “abacate” hoje. Veja estes:"), ("banana, tomate e sebola", "resultados para"), ("carvão", "Não temos “carvão” hoje.")):
        campo.fill(""); campo.press_sequentially(q, delay=25); pg.wait_for_timeout(1100); tela = pg.evaluate("() => document.body.innerText")
        check(f"na tela: “{q}”", frase in tela, tela[:300]); check(f"na tela: “{q}” não vaza para o lado", pg.evaluate("() => document.documentElement.scrollWidth <= innerWidth"))
        if OUT: os.makedirs(OUT, exist_ok=True); pg.screenshot(path=f"{OUT}/busca-{q.split(',')[0]}.png")
    pg.evaluate("() => FruviCollect.flush()"); pg.wait_for_timeout(700); ev = [e for x in envios if x for e in (lambda j: j if isinstance(j, list) else j.get("events", []))(json.loads(x)) if str(e.get("type", "")).startswith("search")]
    tipo = {e.get("query"): e["type"] for e in ev}; check("painel recebe o que a loja não tem", tipo.get("abacate") == "search_no_result" and tipo.get("aipim") == "search", tipo)
    campo.fill("sebola"); pg.wait_for_timeout(300); pg.evaluate("() => addQuickProduct(ddSearchResults('sebola')[0].id)"); check("produto achado entra na sacola", pg.evaluate("() => state.cart.length") == 1)
    check("nenhum código da busca rodou na página", not pg.evaluate("() => window.furou")); check("nenhum erro na página", not erros, erros)
    br.close()
print(f"{total - len(fails)}/{total} certas" + (" · falhas: " + "; ".join(fails) if fails else "")); sys.exit(bool(fails))
