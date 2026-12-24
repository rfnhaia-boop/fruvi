"""Pesquisa de mercado do começo ao fim, no servidor e num navegador de verdade. Só em servidor local, com banco descartável e novo.
Os 15 produtos recebem um resultado fictício (scripts/pesquisa_exemplo.py). Nenhuma ferramenta de IA nem site externo é chamado.
Uso: python -X utf8 scripts/test-pesquisa.py http://localhost:5192 [pasta-para-prints] [arquivo-sqlite-descartavel]
Com o arquivo SQLite, no fim as tabelas da pesquisa são retiradas para provar que a loja vende sem elas."""
import io, json, os, sqlite3, sys, threading, time, urllib.error, urllib.request, zipfile
from playwright.sync_api import sync_playwright
from pesquisa_exemplo import build

BASE = sys.argv[1].rstrip("/")
PRINTS = sys.argv[2] if len(sys.argv) > 2 and sys.argv[2] != "-" else None
SQLITE = sys.argv[3] if len(sys.argv) > 3 else None
assert BASE.split("//")[1].split(":")[0] in ("localhost", "127.0.0.1"), "somente servidor local"
total, fails, stamp = 0, [], str(int(time.time()))


def check(name, ok, detail=""):
    global total
    total += 1
    print(("ok   " if ok else "FALHA ") + name, "" if ok else str(detail)[:300])
    if not ok:
        fails.append(name)


def api(method, path, body=None, token=None, raw=None):
    data = raw if raw is not None else json.dumps(body).encode() if body is not None else None
    req = urllib.request.Request(BASE + path, method=method, data=data, headers={"Content-Type": "application/json", **({"Authorization": "Bearer " + token} if token else {})})
    for _ in range(3):
        try:
            with urllib.request.urlopen(req, timeout=60) as r:
                out = r.read()
                return r.status, json.loads(out) if out[:1] in (b"{", b"[") else out
        except urllib.error.HTTPError as e:
            out = e.read()
            if e.code == 429:
                time.sleep(20)
                continue
            return e.code, json.loads(out) if out[:1] == b"{" else out
    return 429, None


owner = api("POST", "/api/auth/login", {"email": "rafael@fruvi.com.br", "password": "fruvi123"})[1]["token"]  # conta de teste do banco local
products = lambda: {p["id"]: p for p in api("GET", "/api/products", token=owner)[1]}
commerce = lambda: {i: (p["price"], p.get("cost"), p["active"], p.get("stockMilli")) for i, p in products().items()}
chosen = [p for p in products().values() if p["active"] and "kg" in p["unit"].lower() and p["unit"].lower().replace(" ", "") == "1kg"][:15]
assert len(chosen) == 15, f"o banco local precisa de 15 produtos por quilo; tem {len(chosen)}"
# um produto abaixo do mínimo protegido: é o caso em que o motor sugere subir mesmo sem tabela de fornecedor
low = chosen[0]
api("PATCH", f"/api/products/{low['id']}", {"price": round(low["cost"] * 1.05, 2), "reason": "correcao"}, owner)
before = commerce()
detail = lambda rid: api("GET", "/api/research/" + rid, token=owner)[1]


def wait_checked(rid):
    for _ in range(40):
        d = detail(rid)
        if d["request"]["status"] not in ("received", "processing"):
            return d
        time.sleep(0.25)
    return d


CENTER = """() => { const d = [...document.querySelectorAll('.fk-pop')].filter(e => e.offsetWidth).pop(); if (!d) return null;
  const r = d.getBoundingClientRect(), s = getComputedStyle(d);
  return { dx: Math.abs(r.left + r.width / 2 - document.documentElement.clientWidth / 2), dy: Math.abs(r.top + r.height / 2 - innerHeight / 2),
           inside: r.left >= 0 && r.top >= 0 && r.right <= innerWidth + 1 && r.bottom <= innerHeight + 1, border: parseFloat(s.borderTopWidth), radius: parseFloat(s.borderTopLeftRadius) }; }"""
OVERFLOW = """() => { const r = document.getElementById('pqRoot'), w = r.getBoundingClientRect(); const out = [...r.querySelectorAll('*')].filter(e => { const b = e.getBoundingClientRect(); return b.width && b.right > w.right + 2 && !e.closest('.pq-nav, .pq-drop input, .fk-sel'); });
  return Math.max(scrollX, document.body.scrollLeft, document.documentElement.scrollLeft, -r.getBoundingClientRect().left, document.documentElement.scrollWidth - document.documentElement.clientWidth, out.length ? 99 : 0); }"""
RAW_SELECTS = "() => [...document.querySelectorAll('#pqRoot select, .fk-pop select')].filter(s => !s.closest('.fk-sel')).length"
SMALL = "() => [...document.querySelectorAll('#pqRoot button, #pqRoot a, .fk-pop button')].filter(e => e.offsetWidth && (e.offsetHeight < 26 || e.scrollWidth > e.clientWidth + 1)).map(e => e.innerText.trim() + ' ' + e.offsetHeight).slice(0, 5)"

with sync_playwright() as pw:
    browser = pw.chromium.launch()
    page = browser.new_page(viewport={"width": 1360, "height": 900}, locale="pt-BR", accept_downloads=True)
    page.set_default_timeout(12000)
    errors, outside = [], []
    page.on("pageerror", lambda e: errors.append(str(e)[:200]))
    page.on("response", lambda r: r.status >= 500 and errors.append(f"{r.status} {r.url}"))
    page.goto(BASE + "/painel", wait_until="domcontentloaded")
    page.wait_for_function("window.FruviApi && FruviApi.login")
    page.evaluate("() => FruviApi.login('rafael@fruvi.com.br','fruvi123')")
    page.reload(wait_until="domcontentloaded")
    page.wait_for_function("typeof osSetProdView === 'function' && window.FruviApi && FruviApi.token")
    page.wait_for_timeout(1200)
    page.evaluate("() => { setOsTab('products'); osSetProdView('inteligencia'); }")
    page.wait_for_function("window.FruviPrecos")
    page.get_by_role("button", name="Mercado", exact=True).click()
    page.wait_for_timeout(900)
    page.get_by_role("button", name="Referências", exact=True).click()  # 04I: o Mercado abre na Comparação
    page.wait_for_timeout(400)
    check("referências continuam em Mercado", "Registrar preço visto no mercado" in page.inner_text("#osWorkspace"))
    page.get_by_role("button", name="Pesquisas", exact=True).click()
    page.wait_for_selector("#pqRoot .pq-models")

    def shot(name):
        if PRINTS:
            os.makedirs(PRINTS, exist_ok=True)
            page.wait_for_timeout(350)
            page.screenshot(path=os.path.join(PRINTS, name + ".png"))

    def area(key):
        page.evaluate("k => FruviPesquisa.go(k)", key)
        page.wait_for_timeout(700)

    # pedir
    page.locator(".pq-model", has_text="Personalizada").click()
    for p in chosen:
        page.locator(f"#pqRoot .pq-list input[aria-label=\"{p['name']}\"]").first.click()
    check("15 produtos escolhidos", "15 produtos" in page.inner_text(".pq-bar"), page.inner_text(".pq-bar"))
    page.fill("#pq-title", "Teste " + stamp)
    check("padrões preenchidos", [page.input_value("#pq-" + k) for k in ("region", "city", "wantedSources", "minIndependent", "maxAgeDays")] == ["Jundiaí/SP", "Jundiaí", "3", "2", "3"])
    check("listas com a seleção da casa", page.evaluate(RAW_SELECTS) == 0)
    shot("1-nova")
    page.get_by_role("button", name="Criar pesquisa").click()
    page.wait_for_selector("#pq-prompt")
    page.wait_for_timeout(500)
    box = page.evaluate(CENTER)
    check("pop-up do pedido no centro, borda da casa", box and box["dx"] < 12 and box["dy"] < 12 and box["inside"] and box["border"] >= 2 and box["radius"] >= 24, box)
    shot("2-prompt")
    texts = set()
    for tool in ("Claude", "ChatGPT", "Gemini", "Qualquer IA"):
        page.locator(".fk-pop .pq-nav button", has_text=tool).click()
        page.wait_for_timeout(500)
        texts.add(page.input_value("#pq-prompt"))
    check("quatro versões do prompt", len(texts) == 4)
    page.context.grant_permissions(["clipboard-read", "clipboard-write"])
    page.get_by_role("button", name="Copiar prompt de pesquisa").click()
    page.wait_for_timeout(400)
    check("copiar leva o texto inteiro", page.evaluate("() => navigator.clipboard.readText()").replace("\r\n", "\n") == page.input_value("#pq-prompt"))
    with page.expect_download() as d:
        page.get_by_role("button", name="Baixar pedido").click()
    text = open(d.value.path(), encoding="utf-8").read()
    request = json.loads(text)
    with page.expect_download() as d:
        page.get_by_role("button", name="Baixar tudo (ZIP)").click()
    names = zipfile.ZipFile(io.BytesIO(open(d.value.path(), "rb").read())).namelist()
    check("ZIP com pedido, prompts e exemplo", {"pedido.json", "prompt-claude.txt", "prompt-chatgpt.txt", "prompt-gemini.txt", "prompt-universal.txt", "exemplo-de-resultado.json"} <= set(names), names)
    rid = request["requestId"]
    check("pedido só com campos permitidos", set(request) == {"schema", "requestId", "kind", "createdAt", "expiresAt", "region", "city", "establishments", "rules", "items"}
          and all(set(i) <= {"itemId", "name", "variety", "classification", "saleUnit", "weightGrams", "presentation"} for i in request["items"]), list(request))
    suppliers = [s["supplier"]["name"] for s in api("GET", "/api/purchasing/suppliers", token=owner)[1]]
    everything = text + "".join(texts)
    check("nenhum custo, fornecedor ou código interno sai", not any(s and s in everything for s in suppliers) and not any(f'"{p["id"]}"' in everything for p in chosen)
          and not any(w in text.lower() for w in ("cost", "margin", "supplier", "stock", "discount", "\"price\"", "token", "custo", "margem")))
    page.keyboard.press("Escape")
    page.wait_for_timeout(200)
    check("Esc fecha", page.locator("#fcModal > *").count() == 0)
    area("pendentes")
    check("aparece em Pendentes", "Teste " + stamp in page.inner_text("#pqRoot"))
    shot("3-pendentes")

    # importar
    price_of = {i["itemId"]: float(i["price"]) for i in detail(rid)["items"]}
    result = build(request, "rs_teste-" + stamp, price_of)
    payload = json.dumps(result, ensure_ascii=False).encode()
    area("importar")
    shot("4-importar")
    page.set_input_files("#pq-arquivo", {"name": "resultado.json", "mimeType": "application/json", "buffer": payload})
    page.wait_for_timeout(400)
    check("reconhece a pesquisa pelo arquivo", page.input_value("#pq-qual") == rid)
    page.get_by_role("button", name="Enviar resultado").last.click()
    page.wait_for_selector("#pqRoot .pq-find", timeout=30000)
    d = wait_checked(rid)
    s = d["summary"]
    check("15 conciliados: 10 encontrados, 2 não, 1 bloqueado, 2 em dúvida", (s["requested"], s["found"], s["notFound"], s["blocked"], s["ambiguous"], s["incomplete"]) == (15, 10, 2, 1, 2, 0), s)
    check("achados guardados com o original", len(d["findings"]) == 32 and all(f["original"] for f in d["findings"]), len(d["findings"]))
    code, again = api("POST", f"/api/research/{rid}/result", token=owner, raw=payload)
    check("reenviar não duplica", code == 200 and again["code"] == "duplicate" and len(detail(rid)["findings"]) == 32, again)
    check("nada comercial mudou", commerce() == before)
    page.wait_for_timeout(1800)
    check("abre em Para decidir", "Para decidir" in page.locator("#pqRoot .lg-btn-sm.active").first.inner_text())
    shot("5-conferencia")
    link = page.locator("#pqRoot a", has_text="Abrir fonte").first
    check("fonte abre só na mão, isolada", link.get_attribute("target") == "_blank" and "noopener" in link.get_attribute("rel") and "noreferrer" in link.get_attribute("rel"))
    check("botões inteiros", page.evaluate(SMALL) == [], page.evaluate(SMALL))

    # conferir
    ready = [f for f in d["findings"] if f["status"] == "pending" and not f["flags"]]
    page.get_by_role("button", name=f"Selecionar {len(ready)} sem aviso").click()
    page.get_by_role("button", name=f"Aceitar {len(ready)} selecionados").click()
    page.wait_for_timeout(500)
    box = page.evaluate(CENTER)
    check("confirmação no centro", box and box["dx"] < 12 and box["dy"] < 12, box)
    page.locator(".fk-pop footer .lg-btn-primary").click()
    page.wait_for_timeout(2500)
    d = detail(rid)
    check("aceitos viraram referência", all(f["marketReferenceId"] for f in d["findings"] if f["status"] == "accepted") and d["summary"]["accepted"] == len(ready), d["summary"])
    odd = next(f for f in d["findings"] if "low" in f["flags"])
    code, out = api("POST", f"/api/research/{rid}/decide", {"ids": [odd["id"]], "action": "accept"}, owner)
    check("preço discrepante guardado e pede confirmação", code == 409 and out["code"] == "needs_review", out)
    page.locator(f"[data-finding='{odd['id']}'] button", has_text="Aceitar").click()
    page.wait_for_timeout(400)
    shot("6-aviso")
    page.get_by_role("button", name="Voltar").click()
    page.locator(f"[data-finding='{odd['id']}'] .pq-grade").click()
    page.wait_for_timeout(400)
    check("detalhe explica a nota", "Qualidade da referência" in page.inner_text(".fk-pop") and "Como chegou no arquivo" in page.inner_text(".fk-pop"))
    shot("7-qualidade")
    page.keyboard.press("Escape")
    bad = next(f for f in d["findings"] if f["status"] == "invalid")
    page.locator(f"[data-finding='{bad['id']}'] .pq-acts button", has_text="Corrigir").click()
    page.wait_for_timeout(500)
    check("seleções da casa no pop-up", page.evaluate(RAW_SELECTS) == 0)
    box = page.evaluate(CENTER)
    check("pop-up de correção cabe", box and box["inside"], box)
    page.fill("#fix-normalPrice", str(bad["original"]["normalPrice"]))
    page.get_by_role("button", name="Salvar correção").click()
    page.wait_for_timeout(500)
    check("correção exige motivo", "motivo" in page.inner_text(".fk-pop .pq-msg.bad"))
    shot("8-corrigir")
    page.fill("#fix-reason", "veio com vírgula")
    page.get_by_role("button", name="Salvar correção").click()
    page.wait_for_timeout(1500)
    f = next(x for x in detail(rid)["findings"] if x["id"] == bad["id"])
    check("original preservado, autoria registrada", f["original"] == bad["original"] and f["corrections"][0]["reason"] == "veio com vírgula" and f["corrections"][0]["by"] and f["normalPrice"] == float(str(bad["original"]["normalPrice"]).replace(",", ".")), f)
    for f in [f for f in detail(rid)["findings"] if f["status"] in ("pending", "invalid")]:
        api("POST", f"/api/research/{rid}/decide", {"ids": [f["id"]], "action": "reject", "note": "teste"}, owner)
    check("pesquisa concluída", detail(rid)["request"]["status"] == "done", detail(rid)["request"]["status"])
    check("aceitar não mudou preço, custo nem estoque", commerce() == before)
    refs = api("GET", "/api/pricing/market", token=owner)[1]
    mine = [m for m in refs if rid in m["source"]]
    check("sem referência repetida", len(mine) == len(ready), (len(mine), len(ready)))

    # motor de preço e Caixa de aprovação
    # um dos pesquisados ganha tabela de fornecedor que pede 8% a mais que o preço de hoje e ainda cabe no mercado
    alvo = next(p for p in api("GET", "/api/state/bootstrap", token=owner)[1]["products"] if p["id"] == d["items"][0]["productId"])
    sup = api("POST", "/api/purchasing/suppliers", {"name": "Fornecedor Pesquisa " + rid[-6:], "defaultDiscountPct": 10}, owner)[1]
    lista = api("POST", "/api/purchasing/lists", {"supplierId": sup["id"], "tableDate": time.strftime("%Y-%m-%d"), "scope": "partial", "text": f"{alvo['name']};{alvo['unit']};{alvo['price'] * 0.8:.2f}".replace(".", ",")}, owner)[1]
    ficha = api("GET", f"/api/purchasing/lists/{lista['id']}", token=owner)[1]
    if ficha["rows"][0]["line"].get("productId") != alvo["id"]: api("PATCH", f"/api/purchasing/lists/{lista['id']}/lines/{ficha['rows'][0]['line']['id']}", {"productId": alvo["id"]}, owner); ficha = api("GET", f"/api/purchasing/lists/{lista['id']}", token=owner)[1]
    code, out = api("POST", f"/api/purchasing/lists/{lista['id']}/approve", {"version": ficha["list"]["version"], "lineIds": [r["line"]["id"] for r in ficha["rows"]], "reason": "teste"}, owner)
    check("tabela aprovada muda o custo e não o preço", code == 200 and out.get("applied") == 1 and commerce()[alvo["id"]][0] == before[alvo["id"]][0], out)
    before = commerce()
    api("POST", "/api/pricing/recommendations/refresh", {}, owner)
    box_items = [x["item"] for x in api("GET", "/api/pricing/recommendations", token=owner)[1]["open"]]
    rec = next((r for r in box_items if r["productId"] in {i["productId"] for i in d["items"]} and "references" in r["detailJson"] and json.loads(r["detailJson"]).get("references")), None)
    check("sugestão espera na Caixa", bool(rec) and rec["status"] == "pending" and commerce() == before, len(box_items))
    if rec:
        trace = api("GET", f"/api/research/trace/{rec['id']}", token=owner)[1]
        check("da sugestão até a fonte", any((x.get("finding") or {}).get("sourceUrl", "").startswith("https://") and x["finding"]["requestId"] == rid for x in trace["sources"]), trace)
        code, out = api("POST", f"/api/pricing/recommendations/{rec['id']}", {"action": "approve", "acceptUnknownMargin": True, "acceptBelowMinimum": True}, owner)
        now = commerce()
        check("só a Caixa muda o preço", code == 200 and [i for i in now if now[i][0] != before[i][0]] == [rec["productId"]], out)
        api("POST", f"/api/pricing/recommendations/{rec['id']}", {"action": "revert"}, owner)
        check("desfazer volta o preço", commerce()[rec["productId"]][0] == before[rec["productId"]][0])

    # reversão de um aceite
    one = next(f for f in detail(rid)["findings"] if f["status"] == "accepted")
    api("POST", f"/api/research/{rid}/decide", {"ids": [one["id"]], "action": "undo"}, owner)
    check("desfazer tira a referência", one["marketReferenceId"] not in {m["id"] for m in api("GET", "/api/pricing/market", token=owner)[1]} and detail(rid)["request"]["status"] == "review")
    api("POST", f"/api/research/{rid}/decide", {"ids": [one["id"]], "action": "accept", "confirm": True}, owner)

    # arquivos inválidos e CSV repetido
    code, made = api("POST", "/api/research/", {"model": "custom", "criteria": {"productIds": [chosen[0]["id"]]}}, owner)
    other = made["data"]["ids"][0]
    api("POST", f"/api/research/{other}/export", {}, owner)
    for name, body, want in (("arquivo grande", b"x" * (2048 * 1024 + 1), 413), ("texto solto", b"segue o resultado", 400), ("versão desconhecida", json.dumps({**result, "schema": "fruvi.research.result/9"}).encode(), 400),
                             ("resultado de outra pesquisa", payload, 400)):
        code, out = api("POST", f"/api/research/{other}/result", token=owner, raw=body)
        check(f"recusa {name}", code == want, (code, out))
    twin = json.dumps({**result, "requestId": other, "resultId": "rs_dupla", "items": [{"itemId": "it_1", "status": "not_found", "findings": []}]}).encode()
    answers = []
    ts = [threading.Thread(target=lambda: answers.append(api("POST", f"/api/research/{other}/result", token=owner, raw=twin)[1].get("code"))) for _ in range(5)]
    [t.start() for t in ts]; [t.join() for t in ts]
    check("cinco envios juntos, um arquivo", sorted(answers) == ["duplicate"] * 4 + ["received"], answers)
    line = f"Loja CSV {stamp};Jundiaí;{chosen[0]['id']};{chosen[0]['name']};;conventional;kg;1;loose;nao;9.90;;;{d['findings'][0]['collectedOn']};;visita;;high"
    csv = {"csv": "estabelecimento;regiao;produto_id;produto;variedade;classificacao;unidade;quantidade;embalagem;atacado;preco;preco_promo;condicao;data;validade;fonte;evidencia;confianca\n" + line + "\n" + line}
    first, second = api("POST", "/api/pricing/market/import", csv, owner), api("POST", "/api/pricing/market/import", csv, owner)
    check("CSV repetido não duplica", first[1].get("imported") == 1 and first[1].get("skipped") == 1 and second[1].get("imported") == 0 and second[1].get("skipped") == 2, (first, second))

    # cobertura, histórico e modelos
    area("cobertura")
    cover = api("GET", "/api/research/coverage", token=owner)[1]
    check("cobertura confere com o servidor", f"{cover['recent']} de {cover['total']} produtos" in page.inner_text("#pqRoot"))
    shot("9-cobertura")
    page.locator("#pqRoot .pq-list input").nth(0).click()
    page.locator("#pqRoot .pq-list input").nth(1).click()
    page.get_by_role("button", name="Pesquisar estes").click()
    page.wait_for_timeout(700)
    check("cobertura leva os escolhidos para uma nova pesquisa", "2 produtos" in page.inner_text(".pq-bar"))
    page.get_by_role("button", name="Salvar modelo").click()
    page.fill("#pq-tpl", "Modelo " + stamp)
    page.locator(".fk-pop footer .lg-btn-primary").click()
    page.wait_for_timeout(900)
    count = len(api("GET", "/api/research/", token=owner)[1])
    check("salvar modelo não pesquisa nada", "Modelo " + stamp in page.inner_text("#pqRoot") and count == 2, count)
    area("historico")
    check("histórico mostra quem pediu", "Teste " + stamp in page.inner_text("#pqRoot"))
    shot("10-historico")

    # celular
    page.set_viewport_size({"width": 390, "height": 844})
    for key in ("nova", "pendentes", "importar", "conferencia", "historico", "cobertura"):
        area(key)
        if key == "conferencia":
            page.evaluate("id => FruviPesquisa.review(id)", rid)
            page.wait_for_selector("#pqRoot .pq-find")
            page.wait_for_timeout(500)
        check(f"celular: {key} sem estouro", page.evaluate(OVERFLOW) <= 1, page.evaluate(OVERFLOW))
        shot("c-" + key)
    page.evaluate("() => FruviPesquisa.openSettings()")
    page.wait_for_timeout(400)
    box = page.evaluate(CENTER)
    check("celular: pop-up cabe na tela", box and box["inside"], box)
    shot("c-configurar")
    page.keyboard.press("Escape")

    # pausa
    api("PATCH", "/api/research/settings", {"paused": True, "pauseReason": "teste"}, owner)
    check("pausada: não cria nem recebe", api("POST", "/api/research/", {"model": "full"}, owner)[1].get("code") == "paused" and api("GET", "/api/research/", token=owner)[0] == 200)

    def buy(label):
        mail = f"cliente-{label}-{stamp}@exemplo.test"
        cli = api("POST", "/api/auth/register", {"name": "Cliente", "email": mail, "password": "Teste12345", "phone": "11999990000"})[1]["token"]
        day = api("GET", "/api/delivery/availability")[1]["days"][1]
        pid = chosen[0]["id"]
        api("PATCH", f"/api/products/{pid}/stock", {"quantity": 50}, owner)
        return api("POST", "/api/orders", {"items": [{"productId": pid, "quantity": 1, "label": "1 un"}], "deliveryDate": day.get("date") or day.get("iso"), "deliverySlot": day["slots"][0]["id"], "address": "Rua de Teste, 1"}, cli)

    code, order = buy("pausa")
    check("loja vende com a central pausada", code == 201, order)
    api("PATCH", "/api/research/settings", {"paused": False}, owner)
    check("nenhum erro de página", not errors, errors[:5])

    if SQLITE:
        con = sqlite3.connect(SQLITE, timeout=20)
        for table in ("ResearchFindings", "ResearchImports", "ResearchItems", "ResearchRequests", "ResearchTemplates", "ResearchSettings"):
            con.execute(f'DROP TABLE "{table}"')
        con.commit(); con.close()
        check("central fora do ar", api("GET", "/api/research/", token=owner)[0] >= 500)
        code, order = buy("sem")
        check("loja vende sem a central", code == 201, order)
        check("painel de preço segue", api("GET", "/api/pricing/products", token=owner)[0] == 200 and api("GET", "/api/pricing/market", token=owner)[0] == 200)
        shop = browser.new_page(viewport={"width": 390, "height": 844})
        shop.goto(BASE + "/", wait_until="domcontentloaded")
        shop.wait_for_timeout(1500)
        check("vitrine abre", chosen[0]["name"] in shop.content() and "painel-pesquisa" not in shop.content())
    browser.close()

print(f"\n{total - len(fails)}/{total} na pesquisa de mercado")
sys.exit(1 if fails else 0)
