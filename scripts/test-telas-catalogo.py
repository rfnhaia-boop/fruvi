"""Telas do catálogo num navegador de verdade (Chromium, sem janela). Só em servidor local, com banco descartável.
Precisa de: pip install playwright pillow && playwright install chromium
Uso: python -X utf8 scripts/test-telas-catalogo.py http://localhost:5193 [pasta-para-prints]"""
import io, json, os, random, re, sys, time, urllib.request
from PIL import Image
from playwright.sync_api import sync_playwright

BASE = sys.argv[1].rstrip("/")
PRINTS = sys.argv[2] if len(sys.argv) > 2 else None
assert BASE.split("//")[1].split(":")[0] in ("localhost", "127.0.0.1"), "somente servidor local"
total, fails = 0, []
run = str(int(time.time()))


def check(name, ok, detail=""):
    global total
    total += 1
    print(("ok   " if ok else "FALHA ") + name, "" if ok else detail)
    if not ok:
        fails.append(name)


def get(path, token=None):
    req = urllib.request.Request(BASE + path, headers={"Authorization": "Bearer " + token} if token else {})
    with urllib.request.urlopen(req, timeout=60) as r:
        return json.loads(r.read())


def photo():
    rnd = random.Random(run)
    img = Image.new("RGB", (8, 8))
    img.putdata([tuple(rnd.randrange(256) for _ in range(3)) for _ in range(64)])
    out = io.BytesIO()
    img.resize((900, 900), Image.NEAREST).save(out, "JPEG", quality=90)
    return out.getvalue()


CENTER = """() => { const d = [...document.querySelectorAll('.fk-pop')].filter(e => e.offsetWidth).pop(); if (!d) return null;
  const r = d.getBoundingClientRect(), s = getComputedStyle(d);
  return { dx: Math.abs(r.left + r.width / 2 - document.documentElement.clientWidth / 2), dy: Math.abs(r.top + r.height / 2 - innerHeight / 2),
           inside: r.left >= 0 && r.top >= 0 && r.right <= innerWidth + 1 && r.bottom <= innerHeight + 1, border: parseFloat(s.borderTopWidth), radius: parseFloat(s.borderTopLeftRadius) }; }"""
RAW_SELECTS = """() => [...document.querySelectorAll('.fk-pop select, #fcFicha select')].filter(s => !s.closest('.fk-sel') && !s.nextElementSibling?.classList.contains('fk-sel') && !s.previousElementSibling?.classList.contains('fk-sel') && s.offsetWidth > 2 && getComputedStyle(s).opacity !== '0').length"""
OVERFLOW = "() => document.documentElement.scrollWidth - document.documentElement.clientWidth"


with sync_playwright() as pw:
    browser = pw.chromium.launch()
    page = browser.new_page(viewport={"width": 1280, "height": 860}, locale="pt-BR")
    page.set_default_timeout(15000)
    errors, watching = [], []
    page.on("pageerror", lambda e: errors.append(str(e)[:200]))
    page.on("response", lambda r: watching and r.status >= 500 and errors.append(f"{r.status} {r.url}"))

    page.goto(BASE + "/painel", wait_until="domcontentloaded")
    page.wait_for_function("window.FruviApi && FruviApi.login")
    page.evaluate("() => FruviApi.login('rafael@fruvi.com.br','fruvi123')")  # conta de teste do banco local
    token = page.evaluate("() => FruviApi.token || localStorage.getItem('fruvi_jwt_painel')")
    page.reload(wait_until="domcontentloaded")
    page.wait_for_function("typeof osSetProdView === 'function' && window.FruviApi && FruviApi.token")
    page.wait_for_timeout(1500)
    page.evaluate("() => { setOsTab('products'); osSetProdView('cadastro'); }")
    page.wait_for_function("window.FruviCatalogo")
    watching.append(True)

    products = lambda: {p["id"]: p for p in get("/api/catalog/products", token)}
    money = lambda: {i: (p["price"], p.get("cost"), p["active"]) for i, p in products().items()}
    stock = lambda: {p["id"]: p.get("stock") for p in get("/api/products", token)}
    before, stock_before, rows = money(), stock(), products()
    live = [p for p in rows.values() if p["state"] != "archived"]

    def shot(name):
        if PRINTS:
            os.makedirs(PRINTS, exist_ok=True)
            page.screenshot(path=os.path.join(PRINTS, name + ".png"))

    def tab(key, seconds=0.9):
        page.evaluate("k => { setOsTab('products'); osSetProdView('cadastro'); FruviCatalogo.set('tab', k); }", key)
        page.wait_for_timeout(int(seconds * 1000))

    # completude
    tab("qualidade")
    page.wait_for_selector("#fcLista .lg-row")
    text = page.inner_text("body")
    check("cadastro abre com todos os produtos", f"{len(live)} produtos" in text)
    check("porcentagem tem explicação", "O que é essa porcentagem?" in text and "10 itens, 10% cada" in text)
    average = round(sum(p["percent"] for p in live) / len(live))
    check("média da tela confere com o servidor", page.locator(f"svg[aria-label='Cadastro {average}% pronto']").count() == 1, average)
    lacking = [p for p in live if any(x["key"] == "presentation" for x in p["pending"])]
    if lacking:
        page.locator("button.lg-btn-glass", has_text="Apresentação").first.click()
        page.wait_for_timeout(300)
        check("filtro mostra só quem falta", page.locator("#fcLista .lg-row").count() == min(150, len(lacking)), len(lacking))
        page.evaluate("() => FruviCatalogo.set('filter','all')")
    target = next(p for p in lacking if p["percent"] < 100)
    page.fill("#fcBusca", target["name"])
    page.wait_for_timeout(300)
    check("busca acha o produto", target["name"] in page.inner_text("#fcLista"))
    page.locator(f"button[aria-label='O que falta em {target['name']}']").click()
    help_text = page.inner_text("#fcLista")
    check("? explica o que falta", "itens para chegar a 100%" in help_text and "+10%" in help_text)
    shot("1-completude")

    # pop-up do produto
    page.locator(f"button[aria-label='Editar {target['name']}']").first.click()
    page.wait_for_selector("#fcf-presentation")
    page.wait_for_timeout(600)
    box = page.evaluate(CENTER)
    check("pop-up do produto no centro", box and box["dx"] < 12 and box["dy"] < 12 and box["inside"], box)
    check("borda e cantos do padrão", box and box["border"] >= 2 and box["radius"] >= 24, box)
    check("listas com a seleção da casa", page.evaluate(RAW_SELECTS) == 0)
    page.fill("#fcf-presentation", "a granel, teste de tela")
    page.get_by_role("button", name="Salvar ficha").click()
    page.wait_for_timeout(1500)
    after = products()[target["id"]]
    check("ficha salva sobe 10%", after["percent"] == target["percent"] + 10, (target["percent"], after["percent"]))
    shot("2-produto")
    page.evaluate("() => osCloseDrawer()")

    # rascunho
    tab("rapido")
    draft = f"Fruta Tela {run}"
    page.fill("#fcNovoNome", draft)
    page.fill("#fcNovoUnidade", "Bandeja 200g")
    page.get_by_role("button", name="Criar rascunho").last.click()
    page.wait_for_selector("#fcf-presentation")
    made = next((p for p in products().values() if p["name"] == draft), None)
    check("cadastro rápido cria rascunho", bool(made) and made["state"] == "draft")
    check("rascunho fora da loja", draft not in json.dumps(get("/api/products"), ensure_ascii=False))
    page.evaluate("() => osCloseDrawer()")

    # fotos: enviar, conferir, trocar e voltar
    page.evaluate("() => { setOsTab('gallery'); state.osGalleryView = 'conferencia'; renderDashboard(); }")
    page.wait_for_selector("#fcGrade")
    shown = {p["id"]: p["imageKey"] for p in products().values()}
    label = f"foto-tela-{run}"
    page.locator("input[type=file][onchange*='FruviCatalogo.upload']").set_input_files({"name": label + ".jpg", "mimeType": "image/jpeg", "buffer": photo()})
    page.wait_for_timeout(2500)
    images = lambda: next((i for i in get("/api/catalog/images", token)["images"] if i["label"] == label), None)
    sent = images()
    check("foto enviada fica sem aprovação", bool(sent) and sent["status"] == "pending", sent)
    check("foto em revisão não aparece para visitante", sent["key"] not in {m["key"] for m in get("/api/media")})
    check("enviar foto não troca nenhum produto", shown == {p["id"]: p["imageKey"] for p in products().values()})
    page.fill("#fcGaleriaBusca", label)
    page.wait_for_timeout(400)
    page.locator("#fcGrade button").first.click()
    page.wait_for_selector("#fcMotivo")
    page.wait_for_timeout(500)
    box = page.evaluate(CENTER)
    check("pop-up da foto no centro", box and box["dx"] < 12 and box["dy"] < 12 and box["inside"], box)
    shot("3-foto")
    page.get_by_role("button", name="Reprovar").click()
    page.wait_for_timeout(700)
    check("reprovar sem motivo não passa", images()["status"] == "pending")
    page.fill("#fcMotivo", "teste de tela")
    page.get_by_role("button", name="Reprovar").click()
    page.wait_for_timeout(1500)
    check("reprovar com motivo", images()["status"] == "rejected")
    page.get_by_role("button", name="Aprovar foto").click()
    page.wait_for_timeout(1500)
    check("aprovar é um clique de gente", images()["status"] == "approved" and bool(images()["decidedBy"]))
    page.evaluate("id => FruviCatalogo.target(id)", made["id"])
    page.wait_for_timeout(300)
    check("compara antes e depois", "Hoje na loja" in page.inner_text("#fcModal") and "Com esta foto" in page.inner_text("#fcModal"))
    page.get_by_role("button", name="Usar como principal").click()
    page.wait_for_timeout(1800)
    check("troca só o produto escolhido", products()[made["id"]]["imageKey"] == sent["key"] and
          all(products()[i]["imageKey"] == k for i, k in shown.items() if i != made["id"]))
    # rascunho nasce sem foto: a segunda troca é que cria um "voltar"
    page.evaluate("id => { FruviCatalogo.view('p_kiwi-verde'); FruviCatalogo.target(id); }", made["id"])
    page.get_by_role("button", name="Usar como principal").click()
    page.wait_for_timeout(1800)
    page.keyboard.press("Escape")
    check("Esc fecha a foto", page.locator("#fcModal > *").count() == 0)
    page.evaluate("id => FruviCatalogo.openProduct(id)", made["id"])
    page.wait_for_selector("#fcFicha")
    page.wait_for_timeout(1200)
    check("histórico oferece voltar a foto", page.locator("#fcFicha button", has_text=re.compile("^Voltar$")).count() >= 1)
    page.locator("#fcFicha button", has_text=re.compile("^Voltar$")).first.click()
    page.wait_for_timeout(1500)
    check("voltar devolve a foto anterior", products()[made["id"]]["imageKey"] == sent["key"])
    page.evaluate("() => osCloseDrawer()")

    # categorias e as outras abas
    tab("categorias", 1.5)
    key = next(c["key"] for c in get("/api/catalog/categories", token) if c["products"])
    feature = lambda: next(c["featured"] for c in get("/api/catalog/categories", token) if c["key"] == key)
    old = feature()
    for expected in (not old, old):
        page.evaluate("k => document.getElementById('fcCatDest-' + k).click()", key)
        page.evaluate("k => FruviCatalogo.saveCategory(k)", key)
        page.wait_for_timeout(1200)
        check(f"categoria: destaque {'ligado' if expected else 'desligado'}", feature() == expected)
    shot("4-categorias")
    for name, phrase in (("buscas", "procuraram na loja"), ("ilustrador", "Lista de trabalho")):
        tab(name, 1.2)
        check(f"aba {name} abre", phrase in page.inner_text("body"))

    # celular
    page.set_viewport_size({"width": 390, "height": 844})
    for name in ("qualidade", "rapido", "categorias", "buscas", "ilustrador"):
        tab(name, 0.7)
        check(f"celular: {name} sem estouro", page.evaluate(OVERFLOW) <= 1, page.evaluate(OVERFLOW))
    page.evaluate("id => FruviCatalogo.openProduct(id)", target["id"])
    page.wait_for_selector("#fcf-presentation")
    page.wait_for_timeout(600)
    box = page.evaluate(CENTER)
    check("celular: pop-up cabe na tela", box and box["inside"], box)
    shot("5-celular")
    page.evaluate("() => osCloseDrawer()")

    # nada comercial mudou
    now = money()
    check("preço, custo e venda iguais", all(now[i] == v for i, v in before.items()), [i for i, v in before.items() if now.get(i) != v])
    current = stock()
    check("estoque igual", all(current.get(i) == v for i, v in stock_before.items()))

    # loja do cliente
    store = browser.new_page(viewport={"width": 390, "height": 844}, locale="pt-BR")
    store.on("pageerror", lambda e: errors.append("loja: " + str(e)[:200]))
    store.goto(BASE + "/", wait_until="domcontentloaded")
    store.wait_for_timeout(2500)
    html = store.content()
    check("loja abre sem as peças do painel", "painel-kit.css" not in [u for u in store.evaluate("() => [...document.querySelectorAll('link[href]')].map(l => l.href.split('/').pop().split('?')[0])")])
    check("loja não mostra rascunho", draft not in html)
    check("nenhum erro de página", not errors, errors[:5])
    browser.close()

print(f"\n{total - len(fails)}/{total} nas telas do catálogo")
sys.exit(1 if fails else 0)
